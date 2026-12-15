using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Data;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

public partial class StudentOnboardingAppService
{
	private static JsonElement[]? ReadRollRules(StudentOnboardingSettings settings)
	{
		try { return new OnboardingRuleConfiguration(settings.ConfigurationJson).Rules("rollNumber").ToArray(); }
		catch (BusinessException exception) when (exception.Code == StudentOnboardingErrorCodes.PolicyScopeInvalid) { return null; }
	}

	private static RollDeleteCandidate[] GetRollDeleteCandidates(StudentOnboardingSettings settings, string? ruleId = null)
	{
		var rules = ReadRollRules(settings) ?? [];
		var predecessors = rules.Select(rule => OnboardingRuleConfiguration.Text(rule, "previousVersionId"))
			.ToHashSet(StringComparer.Ordinal);
		return rules.Where(rule => ruleId == null || OnboardingRuleConfiguration.Text(rule, "id") == ruleId)
			.Select(rule =>
			{
				var id = OnboardingRuleConfiguration.Text(rule, "id");
				var classes = OnboardingRuleConfiguration.Text(rule, "classMode") == "selected"
					? OnboardingRuleConfiguration.Ids(rule, "standardIds") : [];
				return new RollDeleteCandidate(id, OnboardingRuleConfiguration.Text(rule, "status") == "draft",
					classes, predecessors.Contains(id));
			}).ToArray();
	}

	private async Task<Dictionary<string, string>> GetRollDeleteBlockReasonsAsync(
		StudentOnboardingSettings settings, RollDeleteCandidate[] candidates, Guid tenantId)
	{
		var blocked = new Dictionary<string, string>(StringComparer.Ordinal);
		if (candidates.Length == 0) return blocked;
		foreach (var candidate in candidates.Where(item => item.HasDependentVersion))
			blocked[candidate.RuleId] = RuleHasDependentVersion;

		if (!settings.AcademicYearId.HasValue && blocked.Count < candidates.Length)
		{
			var yearSettings = await settingsRepository.GetListAsync(item => item.TenantId == tenantId && item.AcademicYearId.HasValue);
			var yearRules = yearSettings.Select(ReadRollRules).ToArray();
			if (yearRules.Any(rules => rules == null))
			{
				foreach (var candidate in candidates)
					blocked.TryAdd(candidate.RuleId, RuleInUse);
				return blocked;
			}
			var predecessors = yearRules.SelectMany(rules => rules!)
				.Select(rule => OnboardingRuleConfiguration.Text(rule, "previousVersionId")).ToHashSet(StringComparer.Ordinal);
			foreach (var candidate in candidates.Where(item => predecessors.Contains(item.RuleId)))
				blocked[candidate.RuleId] = RuleHasDependentVersion;
		}

		var published = candidates.Where(item => !item.IsDraft && !blocked.ContainsKey(item.RuleId)).ToArray();
		if (published.Length == 0) return blocked;
		using var includeHistory = LazyServiceProvider.LazyGetRequiredService<IDataFilter>().Disable<ISoftDelete>();
		try
		{
			// Individual legacy assignments do not store a rule ID. Class-level evidence also
			// protects rules whose historical division, campus or priority cannot be reconstructed.
			var usage = await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>()
				.GetHistoricalUsageAsync(tenantId, settings.AcademicYearId,
					found => published.All(candidate => candidate.MayHaveBeenUsed(found)));
			foreach (var candidate in published.Where(candidate => candidate.MayHaveBeenUsed(usage)))
				blocked[candidate.RuleId] = RuleInUse;
		}
		catch (JsonException)
		{
			foreach (var candidate in published)
				blocked[candidate.RuleId] = RuleInUse;
		}
		return blocked;
	}

	private sealed record RollDeleteCandidate(string RuleId, bool IsDraft, Guid[] ClassIds, bool HasDependentVersion)
	{
		public bool MayHaveBeenUsed(HashSet<Guid?> usage) =>
			usage.Contains(null) || (ClassIds.Length == 0 ? usage.Count > 0 : ClassIds.Any(id => usage.Contains(id)));
	}
}
