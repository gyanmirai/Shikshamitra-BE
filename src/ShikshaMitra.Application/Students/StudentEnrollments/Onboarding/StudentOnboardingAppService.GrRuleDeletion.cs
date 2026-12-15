using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

public partial class StudentOnboardingAppService
{
	private const string RuleInUse = "InUse";
	private const string RuleHasDependentVersion = "DependentVersion";

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Delete)]
	public Task<StudentOnboardingSettingsDto> DeleteGrNumberRuleAsync(string ruleId, Guid? academicYearId, string? concurrencyStamp) =>
		DeleteNumberingRuleAsync(ruleId, academicYearId, concurrencyStamp, isRoll: false);

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Delete)]
	public Task<StudentOnboardingSettingsDto> DeleteRollNumberRuleAsync(string ruleId, Guid? academicYearId, string? concurrencyStamp) =>
		DeleteNumberingRuleAsync(ruleId, academicYearId, concurrencyStamp, isRoll: true);

	private async Task<StudentOnboardingSettingsDto> DeleteNumberingRuleAsync(string ruleId, Guid? academicYearId, string? concurrencyStamp, bool isRoll)
	{
		var tenantId = CurrentTenant.Id ?? throw OnboardingRuleConfiguration.Invalid("Choose a school before deleting a numbering rule.");
		await EnsureSettingsScopeAsync(academicYearId);
		StudentOnboardingSettings settings;
		try
		{
			// Identifier assignments read their settings and record usage in a serializable transaction.
			using var deletion = unitOfWorkManager.Begin(new AbpUnitOfWorkOptions
			{
				IsTransactional = true,
				IsolationLevel = IsolationLevel.Serializable
			}, requiresNew: true);
			settings = await settingsRepository.FindAsync(item => item.TenantId == tenantId && item.AcademicYearId == academicYearId)
				?? throw new EntityNotFoundException(typeof(StudentOnboardingSettings), ruleId);
			EnsureConcurrency(settings, concurrencyStamp);
			string? blocked;
			if (isRoll)
			{
				var candidates = GetRollDeleteCandidates(settings, ruleId);
				if (candidates.Length == 0) throw new EntityNotFoundException(typeof(StudentOnboardingSettings), ruleId);
				var reasons = await GetRollDeleteBlockReasonsAsync(settings, candidates, tenantId);
				blocked = reasons.GetValueOrDefault(ruleId);
			}
			else
			{
				var candidate = GetGrDeleteCandidates(settings).SingleOrDefault(item => item.RuleId == ruleId)
					?? throw new EntityNotFoundException(typeof(StudentOnboardingSettings), ruleId);
				var usedKeys = await GetUsedGrRuleKeysAsync([candidate], tenantId);
				blocked = GrRuleDeleteBlockReason(candidate, usedKeys);
			}
			if (blocked != null)
				throw new BusinessException(StudentOnboardingErrorCodes.IdentifierSeriesInUse)
					.WithData("ReasonCode", (isRoll ? "RollNumberRule" : "GrNumberRule") +
						(blocked == RuleInUse ? "InUse" : "HasDependentVersion"));
			if (isRoll) settings.DeleteUnusedRollNumberRule(ruleId);
			else settings.DeleteUnusedGrNumberRule(ruleId);
			await settingsRepository.UpdateAsync(settings, autoSave: true);
			await deletion.CompleteAsync();
		}
		catch (Exception exception) when (exception is AbpDbConcurrencyException || StudentOnboardingRollConflictMapper.IsSerializationConflict(exception))
		{
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict);
		}
		return (await MapSettingsWithDeleteCapabilitiesAsync([settings]))[0];
	}

	private async Task<IReadOnlyList<StudentOnboardingSettingsDto>> MapSettingsWithDeleteCapabilitiesAsync(
		IReadOnlyList<StudentOnboardingSettings> settings)
	{
		var results = settings.Select(MapSettings).ToArray();
		if (settings.Count == 0 || CurrentTenant.Id is not Guid tenantId || CurrentUser.Id is not Guid userId ||
			!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Delete)) return results;

		var scope = await userScopeService.GetUserScopeAsync(userId);
		var writable = settings.Where(item => CanManageSharedSettings(scope, item.AcademicYearId))
			.ToDictionary(item => item.Id);
		var candidatesBySettings = writable.ToDictionary(item => item.Key, item => GetGrDeleteCandidates(item.Value));
		var usedKeys = await GetUsedGrRuleKeysAsync(candidatesBySettings.Values.SelectMany(items => items), tenantId);
		foreach (var result in results)
		{
			if (!candidatesBySettings.TryGetValue(result.Id, out var candidates)) continue;
			var deletable = new List<string>();
			var blocked = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach (var candidate in candidates)
			{
				var reason = GrRuleDeleteBlockReason(candidate, usedKeys);
				if (reason == null) deletable.Add(candidate.RuleId);
				else blocked[candidate.RuleId] = reason;
			}
			result.DeletableGrNumberRuleIds = deletable;
			result.GrNumberRuleDeleteBlockReasons = blocked;
			var record = writable[result.Id];
			var rollCandidates = GetRollDeleteCandidates(record);
			var rollReasons = await GetRollDeleteBlockReasonsAsync(record, rollCandidates, tenantId);
			result.DeletableRollNumberRuleIds = rollCandidates.Select(candidate => candidate.RuleId)
				.Where(id => !rollReasons.ContainsKey(id)).ToArray();
			result.RollNumberRuleDeleteBlockReasons = rollReasons;
		}
		return results;
	}

	private static IReadOnlyList<GrDeleteCandidate> GetGrDeleteCandidates(StudentOnboardingSettings settings)
	{
		OnboardingRuleConfiguration configuration;
		try { configuration = new OnboardingRuleConfiguration(settings.ConfigurationJson); }
		catch (BusinessException exception) when (exception.Code == StudentOnboardingErrorCodes.PolicyScopeInvalid) { return []; }
		var rules = configuration.Rules("grNumber").ToArray();
		var predecessorIds = rules.Select(rule => OnboardingRuleConfiguration.Text(rule, "previousVersionId")).ToHashSet(StringComparer.Ordinal);
		return rules.Select(rule =>
		{
			var id = OnboardingRuleConfiguration.Text(rule, "id");
			var key = OnboardingRuleConfiguration.Text(rule, "status") == "draft" ? null : StudentGrNumberAllocator.GetRuleKey(configuration, rule);
			return new GrDeleteCandidate(id, key, predecessorIds.Contains(id));
		}).ToArray();
	}

	private async Task<HashSet<string>> GetUsedGrRuleKeysAsync(IEnumerable<GrDeleteCandidate> candidates, Guid tenantId)
	{
		var keys = candidates.Select(candidate => candidate.RuleKey).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
		if (keys.Length == 0) return [];
		using var includeHistory = LazyServiceProvider.LazyGetRequiredService<IDataFilter>().Disable<ISoftDelete>();
		var years = await AsyncExecuter.ToListAsync((await academicYearRepository.GetQueryableAsync())
			.Where(year => year.TenantId == tenantId).Select(year => year.Id));
		var scopes = years.Select(id => id.ToString("N")).Append("school").ToArray();
		var idsByKey = new Dictionary<Guid, string>();
		foreach (var key in keys)
		foreach (var scope in scopes)
			idsByKey.Add(GrNumbers.GetSeriesId(key, scope), key);
		var seriesIds = idsByKey.Keys.ToArray();
		var linkedIds = await AsyncExecuter.ToListAsync((await allocationRepository.GetQueryableAsync())
			.Where(allocation => allocation.TenantId == tenantId && Enumerable.Contains(seriesIds, allocation.NumberSeriesId))
			.Select(allocation => allocation.NumberSeriesId).Distinct());
		// A configured counter is persisted only when assigning a number. It also records prior use if a reservation changed series.
		var materializedIds = await AsyncExecuter.ToListAsync((await seriesRepository.GetQueryableAsync())
			.Where(series => series.TenantId == tenantId && Enumerable.Contains(seriesIds, series.Id)).Select(series => series.Id));
		return linkedIds.Concat(materializedIds).Select(id => idsByKey[id]).ToHashSet(StringComparer.Ordinal);
	}

	private static string? GrRuleDeleteBlockReason(GrDeleteCandidate candidate, HashSet<string> usedKeys) =>
		candidate.RuleKey != null && usedKeys.Contains(candidate.RuleKey) ? RuleInUse :
		candidate.HasDependentVersion ? RuleHasDependentVersion : null;

	private sealed record GrDeleteCandidate(string RuleId, string? RuleKey, bool HasDependentVersion);
}
