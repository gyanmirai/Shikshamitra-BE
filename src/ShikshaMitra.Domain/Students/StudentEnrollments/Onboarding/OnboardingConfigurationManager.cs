using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

public class OnboardingConfigurationManager(
	IRepository<StudentOnboardingSettings, Guid> settingsRepository,
	IRepository<EducationBoard, Guid> boardsRepository,
	IRepository<EducationMedium, Guid> mediumsRepository,
	IRepository<EducationMediumStage, Guid> stagesRepository,
	IRepository<Standard, Guid> standardsRepository,
	IRepository<Division, Guid> divisionsRepository,
	IRepository<AdmissionCampus, Guid> campusesRepository) : DomainService
{
	public async Task<OnboardingRuleConfiguration?> GetAsync(Guid yearId)
	{
		var records = await settingsRepository.GetListAsync(s => s.AcademicYearId == yearId || s.AcademicYearId == null);
		var record = records.OrderByDescending(s => s.AcademicYearId.HasValue).FirstOrDefault();
		return record == null ? null : new OnboardingRuleConfiguration(record.ConfigurationJson);
	}

	public async Task ValidateAsync(string json, Guid? yearId, string? previousJson = null)
	{
		var config = new OnboardingRuleConfiguration(json);
		using var previous = ReadPreviousConfiguration(previousJson);
		// Named readiness profiles are retained as legacy data. They no longer participate
		// in active setup, so stale Offering links must not block portal access settings.
		var activeApplicabilities = config.Rules("grNumber").Concat(config.Rules("rollNumber"))
			.Concat(config.Rules("divisionChange")).ToList();
		// Only hierarchy keys and display-name parts are needed. Scalar projections keep
		// recursive academic AutoIncludes out of this configuration-validation read.
		var boards = await AsyncExecuter.ToListAsync((await boardsRepository.GetQueryableAsync())
			.Select(b => new { b.Id, b.AcademicYearId, b.Type }));
		var mediums = await AsyncExecuter.ToListAsync((await mediumsRepository.GetQueryableAsync())
			.Select(m => new { m.Id, m.EducationBoardId, m.Name }));
		var stages = await AsyncExecuter.ToListAsync((await stagesRepository.GetQueryableAsync())
			.Select(s => new { s.Id, s.EducationMediumId, s.Name }));
		var standards = await AsyncExecuter.ToListAsync((await standardsRepository.GetQueryableAsync())
			.Select(s => new { s.Id, s.EducationMediumStageId }));
		var divisions = await AsyncExecuter.ToListAsync((await divisionsRepository.GetQueryableAsync())
			.Select(d => new { d.Id, d.StandardId }));
		var activeCampusIds = (await AsyncExecuter.ToListAsync((await campusesRepository.GetQueryableAsync())
			.Where(c => c.IsActive).Select(c => c.Id))).ToHashSet();
		var paths = new[]
		{
			boards.Where(b => !yearId.HasValue || b.AcademicYearId == yearId).ToDictionary(b => b.Id, _ => (Guid?)null),
			mediums.ToDictionary(m => m.Id, m => (Guid?)m.EducationBoardId),
			stages.ToDictionary(s => s.Id, s => (Guid?)s.EducationMediumId),
			standards.ToDictionary(s => s.Id, s => (Guid?)s.EducationMediumStageId),
			divisions.ToDictionary(d => d.Id, d => (Guid?)d.StandardId)
		};
		var availableSchoolLevelNames = config.AvailableSchoolLevelNames;
		var publishedGrRules = ReadPublishedRules(previous, "grNumber");
		var scopedGrRules = config.Rules("grNumber")
			.Where(rule => OnboardingRuleConfiguration.Text(rule, "grUniquenessScope") == "section" &&
				OnboardingRuleConfiguration.Text(rule, "status") != "superseded" &&
				!publishedGrRules.ContainsKey(OnboardingRuleConfiguration.Text(rule, "id"))).ToArray();
		if (availableSchoolLevelNames != null || scopedGrRules.Length > 0)
		{
			var mediumById = mediums.ToDictionary(m => m.Id);
			var boardById = boards.ToDictionary(b => b.Id);
			var levelById = stages.Where(stage => mediumById.ContainsKey(stage.EducationMediumId) &&
				boardById.ContainsKey(mediumById[stage.EducationMediumId].EducationBoardId))
				.Where(stage => !yearId.HasValue ||
					boardById[mediumById[stage.EducationMediumId].EducationBoardId].AcademicYearId == yearId)
				.ToDictionary(stage => stage.Id, stage =>
				{
					var medium = mediumById[stage.EducationMediumId];
					var board = boardById[medium.EducationBoardId];
					return SchoolLevelName(stage.Name, board.Type.ToString(), medium.Name);
				});
			foreach (var rule in scopedGrRules)
				if (OnboardingRuleConfiguration.Ids(rule, "academicMediumStageIds")
					.Where(levelById.ContainsKey).Select(id => levelById[id])
					.Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
					throw OnboardingRuleConfiguration.Invalid("Choose one school section for the GR series.");
			if (availableSchoolLevelNames != null)
			{
				var selectedNames = availableSchoolLevelNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
				if (selectedNames.Any(name => !levelById.Values.Contains(name, StringComparer.OrdinalIgnoreCase)))
					throw OnboardingRuleConfiguration.Invalid("Selected onboarding school levels are not configured for this scope.");
				foreach (var rule in activeApplicabilities.Where(rule =>
					OnboardingRuleConfiguration.Text(rule, "stageMode") == "selected"))
					if (OnboardingRuleConfiguration.Ids(rule, "academicMediumStageIds")
						.Any(id => levelById.TryGetValue(id, out var name) && !selectedNames.Contains(name)))
						throw OnboardingRuleConfiguration.Invalid("Existing rules target a hidden onboarding school level.");
			}
		}
		foreach (var rule in activeApplicabilities)
		{
			var campusMode = OnboardingRuleConfiguration.Text(rule, "campusMode", "all");
			var campusIds = OnboardingRuleConfiguration.Ids(rule, "campusIds");
			if (campusMode is not ("all" or "selected") ||
				campusMode == "selected" && campusIds.Length == 0 ||
				campusIds.Distinct().Count() != campusIds.Length ||
				campusIds.Any(id => !activeCampusIds.Contains(id)))
				throw OnboardingRuleConfiguration.Invalid("Select valid active campus coverage.");
			HashSet<Guid>? parents = null;
			for (var i = 0; i < OnboardingRuleConfiguration.Levels.Length; i++)
			{
				var (modeKey, idsKey, _) = OnboardingRuleConfiguration.Levels[i];
				var mode = OnboardingRuleConfiguration.Text(rule, modeKey);
				var ids = OnboardingRuleConfiguration.Ids(rule, idsKey);
				if (mode is not ("all" or "selected") || mode == "selected" && ids.Length == 0 || ids.Distinct().Count() != ids.Length)
					throw OnboardingRuleConfiguration.Invalid($"Select valid {idsKey} coverage.");
				var available = paths[i].Where(pair => parents == null || pair.Value.HasValue && parents.Contains(pair.Value.Value))
					.Select(pair => pair.Key).ToHashSet();
				if (ids.Any(id => !available.Contains(id)))
					throw OnboardingRuleConfiguration.Invalid($"The selected {idsKey} do not belong to the selected academic hierarchy/year.");
				parents = mode == "all" ? available : ids.ToHashSet();
			}
		}
		foreach (var section in new[] { "grNumber", "rollNumber", "divisionChange" })
		{
			var rules = config.Rules(section).ToList();
			if (rules.Select(r => OnboardingRuleConfiguration.Text(r, "id")).Distinct().Count() != rules.Count ||
				rules.Any(r => string.IsNullOrWhiteSpace(OnboardingRuleConfiguration.Text(r, "id"))))
				throw OnboardingRuleConfiguration.Invalid($"Duplicate or missing {section} rule IDs.");
			var publishedRules = rules.Where(OnboardingRuleConfiguration.IsPublished).ToList();
			var existingPublished = ReadPublishedRules(previous, section);
			ValidateConflicts(section, publishedRules, existingPublished);
			foreach (var rule in rules)
			{
				var date = OnboardingRuleConfiguration.Text(rule, section == "divisionChange" ? "effectiveDate" : "effectiveFrom");
				if (!string.IsNullOrWhiteSpace(date) && !DateTime.TryParseExact(date, "yyyy-MM-dd",
					System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
					throw OnboardingRuleConfiguration.Invalid("Effective dates must be valid yyyy-MM-dd dates.");
				var max = OnboardingRuleConfiguration.Number(rule, "maximumNumber");
				if (max < 0 || max > 0 && max < OnboardingRuleConfiguration.Number(rule, "startingNumber"))
					throw OnboardingRuleConfiguration.Invalid("Maximum number must not be below the starting number.");
			}
			if (section is "grNumber" or "rollNumber")
				foreach (var rule in rules)
					if (OnboardingRuleConfiguration.Number(rule, "startingNumber") < 1 ||
						section == "grNumber" && OnboardingRuleConfiguration.Number(rule, "padding") is < 1 or > 20)
						throw OnboardingRuleConfiguration.Invalid("Number series require a positive starting number and valid padding.");
		}
	}

	public static string SchoolLevelName(string name, string boardType, string medium)
	{
		var prefix = $"{boardType} - {medium} - ";
		return (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? name[prefix.Length..] : name).Trim();
	}

	private static JsonDocument? ReadPreviousConfiguration(string? previousJson)
	{
		if (previousJson == null) return null;
		try { return JsonDocument.Parse(previousJson); }
		catch (JsonException) { return null; }
	}

	private static IReadOnlyDictionary<string, JsonElement> ReadPublishedRules(JsonDocument? previous, string section)
	{
		var rules = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
		if (previous?.RootElement.ValueKind == JsonValueKind.Object && previous.RootElement.TryGetProperty(section, out var existingSection) &&
			existingSection.ValueKind == JsonValueKind.Object && existingSection.TryGetProperty("configurations", out var rows) &&
			rows.ValueKind == JsonValueKind.Array)
		{
			foreach (var rule in rows.EnumerateArray().Where(rule => rule.ValueKind == JsonValueKind.Object && OnboardingRuleConfiguration.IsPublished(rule)))
				rules.TryAdd(OnboardingRuleConfiguration.Text(rule, "id"), rule);
		}
		return rules;
	}

	private static void ValidateConflicts(string section, IReadOnlyList<JsonElement> rules,
		IReadOnlyDictionary<string, JsonElement> existingPublished)
	{
		for (var i = 0; i < rules.Count; i++)
		for (var j = i + 1; j < rules.Count; j++)
		{
			var a = rules[i];
			var b = rules[j];
			if (OnboardingRuleConfiguration.Score(a) != OnboardingRuleConfiguration.Score(b)) continue;
			if (OnboardingRuleConfiguration.Text(a, "campusMode", "all") == "selected" &&
				OnboardingRuleConfiguration.Text(b, "campusMode", "all") == "selected" &&
				!OnboardingRuleConfiguration.Ids(a, "campusIds").Intersect(OnboardingRuleConfiguration.Ids(b, "campusIds")).Any())
				continue;
			if (!OnboardingRuleConfiguration.Levels.All(level =>
				OnboardingRuleConfiguration.Text(a, level.Mode) == "all" || OnboardingRuleConfiguration.Text(b, level.Mode) == "all" ||
				OnboardingRuleConfiguration.Ids(a, level.Ids).Intersect(OnboardingRuleConfiguration.Ids(b, level.Ids)).Any()))
				continue;

			const string reason = "Rules with the same priority cannot overlap. Narrow their academic coverage.";
			if (section is "grNumber" or "rollNumber")
			{
				var published = existingPublished.TryGetValue(OnboardingRuleConfiguration.Text(a, "id"), out var existing)
					|| existingPublished.TryGetValue(OnboardingRuleConfiguration.Text(b, "id"), out existing) ? existing : a;
				throw OnboardingRuleConfiguration.NumberingPublicationConflict(section, published, "NumberingRuleOverlap", reason);
			}
			throw OnboardingRuleConfiguration.Invalid(reason);
		}
	}
}
