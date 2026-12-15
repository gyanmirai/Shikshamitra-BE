using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

public class StudentOnboardingSettings : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid? AcademicYearId { get; private set; }
	public int SchemaVersion { get; private set; }
	public string ConfigurationJson { get; private set; } = "{}";

	protected StudentOnboardingSettings() { }

	public StudentOnboardingSettings(Guid id, Guid? tenantId, Guid? academicYearId,
		int schemaVersion, string configurationJson) : base(id)
	{
		TenantId = tenantId;
		AcademicYearId = academicYearId;
		UpdateConfiguration(schemaVersion, configurationJson, true);
	}

	public static StudentOnboardingSettings CreateAcademicYearOverride(Guid id, StudentOnboardingSettings schoolSettings,
        Guid academicYearId, int schemaVersion, string configurationJson)
    {
        if (schoolSettings.AcademicYearId.HasValue || academicYearId == Guid.Empty)
            throw OnboardingRuleConfiguration.Invalid("Only persisted school settings can be inherited by an academic year override.");
        var settings = new StudentOnboardingSettings(id, schoolSettings.TenantId, academicYearId, schemaVersion, "{}");
        settings.ConfigurationJson = schoolSettings.ConfigurationJson;
        settings.Update(schemaVersion, configurationJson);
        return settings;
    }

	public void Update(int schemaVersion, string configurationJson) => UpdateConfiguration(schemaVersion, configurationJson, false);

	public void DeleteUnusedGrNumberRule(string ruleId) => DeleteUnusedNumberingRule("grNumber", "GrNumberRule", ruleId);

	public void DeleteUnusedRollNumberRule(string ruleId) => DeleteUnusedNumberingRule("rollNumber", "RollNumberRule", ruleId);

	private void DeleteUnusedNumberingRule(string section, string reasonPrefix, string ruleId)
	{
		var configuration = JsonNode.Parse(ConfigurationJson)!;
		var rules = configuration[section]!["configurations"]!.AsArray();
		var rule = rules.SingleOrDefault(candidate => candidate?["id"]?.GetValue<string>() == ruleId)
			?? throw new EntityNotFoundException(typeof(StudentOnboardingSettings), ruleId);
		if (rules.Any(candidate => candidate?["previousVersionId"]?.GetValue<string>() == ruleId))
			throw new BusinessException(StudentOnboardingErrorCodes.IdentifierSeriesInUse)
				.WithData("ReasonCode", reasonPrefix + "HasDependentVersion");
		rules.Remove(rule);
		ConfigurationJson = configuration.ToJsonString();
	}

	private void UpdateConfiguration(int schemaVersion, string configurationJson, bool allowLegacyInitialization)
	{
		if (schemaVersion != StudentOnboardingSettingsConsts.CurrentSchemaVersion)
			throw new ArgumentOutOfRangeException(nameof(schemaVersion));
		SchemaVersion = schemaVersion;
		ValidatePublishedVersions(ConfigurationJson, configurationJson, allowLegacyInitialization);
		ConfigurationJson = Check.NotNullOrWhiteSpace(configurationJson,
			nameof(configurationJson), StudentOnboardingSettingsConsts.MaxConfigurationLength).Trim();
	}

	private static void ValidatePublishedVersions(string previousJson, string nextJson, bool allowLegacyInitialization)
	{
		using var previous = ParseNumberingHistory(previousJson);
		using var next = JsonDocument.Parse(nextJson);
		foreach (var section in new[] { "grNumber", "rollNumber" })
		{
			var oldRows = ReadExistingNumberingRules(previous.RootElement, section);
			if (!next.RootElement.TryGetProperty(section, out var nextSection) || !nextSection.TryGetProperty("configurations", out var nextRows))
			{
				if (oldRows.Any(rule => OnboardingRuleConfiguration.IsPublished(rule) || OnboardingRuleConfiguration.Text(rule, "status") == "superseded"))
					throw OnboardingRuleConfiguration.Invalid("Published numbering history cannot be removed.");
				continue;
			}
			var newRows = System.Linq.Enumerable.ToArray(nextRows.EnumerateArray());
			foreach (var newRule in newRows)
			{
				var id = OnboardingRuleConfiguration.Text(newRule, "id");
				var oldRule = System.Linq.Enumerable.FirstOrDefault(oldRows, r => OnboardingRuleConfiguration.Text(r, "id") == id);
				var status = OnboardingRuleConfiguration.Text(newRule, "status");
				if (oldRule.ValueKind != System.Text.Json.JsonValueKind.Object && status != "draft" &&
					!(allowLegacyInitialization && string.IsNullOrWhiteSpace(status)))
					throw OnboardingRuleConfiguration.Invalid("Create and save a draft before publishing a numbering rule.");
				if (OnboardingRuleConfiguration.IsPublished(newRule) && OnboardingRuleConfiguration.Text(oldRule, "status") == "draft")
				{
					var predecessorId = OnboardingRuleConfiguration.Text(newRule, "previousVersionId");
					if (!string.IsNullOrWhiteSpace(predecessorId))
					{
						var predecessor = System.Linq.Enumerable.FirstOrDefault(oldRows, r => OnboardingRuleConfiguration.Text(r, "id") == predecessorId);
						if (predecessor.ValueKind != System.Text.Json.JsonValueKind.Object || !OnboardingRuleConfiguration.IsPublished(predecessor))
							throw OnboardingRuleConfiguration.Invalid("This draft is based on an older superseded version. Create a draft from the current published rule.");
						if (SameNumberingSettings(section, predecessor, newRule))
							throw OnboardingRuleConfiguration.NumberingPublicationConflict(section, predecessor,
								"NumberingRuleUnchanged", "Change the draft settings before publishing a new version.");
					}
				}
			}
			foreach (var oldRule in oldRows)
			{
				var oldStatus = OnboardingRuleConfiguration.Text(oldRule, "status");
                var legacyPublished = string.IsNullOrWhiteSpace(oldStatus) && OnboardingRuleConfiguration.IsPublished(oldRule);
                if (legacyPublished) oldStatus = "published";
				if (oldStatus is not ("published" or "superseded")) continue;
				var id = OnboardingRuleConfiguration.Text(oldRule, "id");
				var newRule = System.Linq.Enumerable.FirstOrDefault(newRows, r => OnboardingRuleConfiguration.Text(r, "id") == id);
				if (newRule.ValueKind != System.Text.Json.JsonValueKind.Object) throw OnboardingRuleConfiguration.Invalid("Published numbering history cannot be removed.");
				var before = System.Text.Json.Nodes.JsonNode.Parse(oldRule.GetRawText())!.AsObject();
				var after = System.Text.Json.Nodes.JsonNode.Parse(newRule.GetRawText())!.AsObject();
				before.Remove("status"); before.Remove("isActive"); after.Remove("status"); after.Remove("isActive");
				if (!System.Text.Json.Nodes.JsonNode.DeepEquals(before, after)) throw OnboardingRuleConfiguration.Invalid("Create a new draft version to edit numbering history.");
				var status = OnboardingRuleConfiguration.Text(newRule, "status");
                if (legacyPublished && string.IsNullOrWhiteSpace(status) && OnboardingRuleConfiguration.IsPublished(newRule)) status = "published";
				if (oldStatus == "superseded" && status != "superseded" || oldStatus == "published" &&
					(status is not ("published" or "superseded") || status == "superseded" && !System.Linq.Enumerable.Any(newRows, r => OnboardingRuleConfiguration.IsPublished(r) && OnboardingRuleConfiguration.Text(r, "previousVersionId") == id)))
					throw OnboardingRuleConfiguration.Invalid("A published rule is superseded only when its next version is published.");
			}
		}
	}

	private static JsonDocument ParseNumberingHistory(string json)
	{
		JsonDocument history;
		try
		{
			history = JsonDocument.Parse(json);
		}
		catch (JsonException)
		{
			throw OnboardingRuleConfiguration.Invalid("The saved numbering history could not be read.");
		}
		if (history.RootElement.ValueKind == JsonValueKind.Object) return history;
		history.Dispose();
		throw OnboardingRuleConfiguration.Invalid("The saved numbering history could not be read.");
	}

	private static JsonElement[] ReadExistingNumberingRules(JsonElement configuration, string section)
	{
		if (!configuration.TryGetProperty(section, out var existingSection)) return [];
		if (existingSection.ValueKind != JsonValueKind.Object)
			throw OnboardingRuleConfiguration.Invalid("The saved numbering history could not be read.");
		if (!existingSection.TryGetProperty("configurations", out var rows)) return [];
		if (rows.ValueKind != JsonValueKind.Array || rows.EnumerateArray().Any(rule => rule.ValueKind != JsonValueKind.Object))
			throw OnboardingRuleConfiguration.Invalid("The saved numbering history could not be read.");
		return rows.EnumerateArray().ToArray();
	}

	private static bool SameNumberingSettings(string section, JsonElement previous, JsonElement draft) =>
		SameCoverage(previous, draft, "campusMode", "campusIds", "all") &&
		OnboardingRuleConfiguration.Levels.All(level => SameCoverage(previous, draft, level.Mode, level.Ids)) &&
		OnboardingRuleConfiguration.Text(previous, "effectiveFrom").Trim() == OnboardingRuleConfiguration.Text(draft, "effectiveFrom").Trim() &&
		(section == "grNumber" ? GrSettings(previous) == GrSettings(draft) : RollSettings(previous) == RollSettings(draft));

	private static bool SameCoverage(JsonElement previous, JsonElement draft, string mode, string ids, string fallback = "")
	{
		var previousMode = OnboardingRuleConfiguration.Text(previous, mode, fallback);
		return previousMode == OnboardingRuleConfiguration.Text(draft, mode, fallback) &&
			(previousMode != "selected" || OnboardingRuleConfiguration.Ids(previous, ids).ToHashSet().SetEquals(OnboardingRuleConfiguration.Ids(draft, ids)));
	}

	private static (string Format, long Start, long Padding, long Maximum, bool Yearly, string UniquenessScope) GrSettings(JsonElement rule) =>
		(string.Join("{SEQUENCE}", OnboardingRuleConfiguration.GrNumberFormatPattern(rule).Split("{SEQUENCE}", StringSplitOptions.TrimEntries)),
			OnboardingRuleConfiguration.Number(rule, "startingNumber", 1),
			OnboardingRuleConfiguration.Number(rule, "padding", 6),
			OnboardingRuleConfiguration.Number(rule, "maximumNumber"),
			OnboardingRuleConfiguration.Text(rule, "sequenceScope") == "academic-year" ||
				OnboardingRuleConfiguration.Text(rule, "resetPolicy") == "academic-year",
			OnboardingRuleConfiguration.Text(rule, "grUniquenessScope"));

	private static (string Ordering, bool PreserveExisting, string Scope, string Timing, string MidYear, bool Reason, bool Approval)
		RollSettings(JsonElement rule) =>
		(new StudentRollOrdering(rule).Signature,
			OnboardingRuleConfiguration.Boolean(rule, "preserveExisting", true),
			OnboardingRuleConfiguration.Text(rule, "numberingScope", "class-division"),
			OnboardingRuleConfiguration.Text(rule, "assignmentTiming", "after-division"),
			OnboardingRuleConfiguration.Text(rule, "midYearHandling", "next-available"),
			OnboardingRuleConfiguration.Boolean(rule, "requireChangeReason"),
			OnboardingRuleConfiguration.Boolean(rule, "requireApproval"));

	public bool MatchesConfiguration(int schemaVersion, string configurationJson) =>
		SchemaVersion == schemaVersion &&
		string.Equals(ConfigurationJson, configurationJson.Trim(), StringComparison.Ordinal);
}
