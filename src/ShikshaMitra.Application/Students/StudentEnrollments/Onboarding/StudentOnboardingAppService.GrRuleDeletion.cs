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
	private const string GrRuleInUse = "InUse";
	private const string GrRuleHasDependentVersion = "DependentVersion";

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Delete)]
	public async Task<StudentOnboardingSettingsDto> DeleteGrNumberRuleAsync(string ruleId, Guid? academicYearId, string? concurrencyStamp)
	{
		var tenantId = CurrentTenant.Id ?? throw OnboardingRuleConfiguration.Invalid("Choose a school before deleting a GR number series.");
		await EnsureSettingsScopeAsync(academicYearId);
		StudentOnboardingSettings settings;
		try
		{
			// GR assignment reads the rule and persists its counter in a serializable transaction.
			using var deletion = unitOfWorkManager.Begin(new AbpUnitOfWorkOptions
			{
				IsTransactional = true,
				IsolationLevel = IsolationLevel.Serializable
			}, requiresNew: true);
			settings = await settingsRepository.FindAsync(item => item.TenantId == tenantId && item.AcademicYearId == academicYearId)
				?? throw new EntityNotFoundException(typeof(StudentOnboardingSettings), ruleId);
			EnsureConcurrency(settings, concurrencyStamp);
			var candidate = GetGrDeleteCandidates(settings).SingleOrDefault(item => item.RuleId == ruleId)
				?? throw new EntityNotFoundException(typeof(StudentOnboardingSettings), ruleId);
			var usedKeys = await GetUsedGrRuleKeysAsync([candidate], tenantId);
			var blocked = GrRuleDeleteBlockReason(candidate, usedKeys);
			if (blocked != null)
				throw new BusinessException(StudentOnboardingErrorCodes.IdentifierSeriesInUse)
					.WithData("ReasonCode", blocked == GrRuleInUse ? "GrNumberRuleInUse" : "GrNumberRuleHasDependentVersion");
			settings.DeleteUnusedGrNumberRule(ruleId);
			await settingsRepository.UpdateAsync(settings, autoSave: true);
			await deletion.CompleteAsync();
		}
		catch (Exception exception) when (exception is AbpDbConcurrencyException || StudentOnboardingRollConflictMapper.IsSerializationConflict(exception))
		{
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict);
		}
		return (await MapSettingsWithGrDeleteCapabilitiesAsync([settings]))[0];
	}

	private async Task<IReadOnlyList<StudentOnboardingSettingsDto>> MapSettingsWithGrDeleteCapabilitiesAsync(
		IReadOnlyList<StudentOnboardingSettings> settings)
	{
		var results = settings.Select(MapSettings).ToArray();
		if (settings.Count == 0 || CurrentTenant.Id is not Guid tenantId || CurrentUser.Id is not Guid userId ||
			!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Delete)) return results;

		var scope = await userScopeService.GetUserScopeAsync(userId);
		var candidatesBySettings = settings.Where(item => CanManageSharedSettings(scope, item.AcademicYearId))
			.ToDictionary(item => item.Id, GetGrDeleteCandidates);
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
		candidate.RuleKey != null && usedKeys.Contains(candidate.RuleKey) ? GrRuleInUse :
		candidate.HasDependentVersion ? GrRuleHasDependentVersion : null;

	private sealed record GrDeleteCandidate(string RuleId, string? RuleKey, bool HasDependentVersion);
}
