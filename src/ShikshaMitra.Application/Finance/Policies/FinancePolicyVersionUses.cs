using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Domain.Finance.Policies;

public class FinancePolicyVersionUses(
	IRepository<FeeStructure, Guid> structures,
	IRepository<FeeStructureMetadata, Guid> metadata,
	IRepository<StudentFeeStructure, Guid> assignments,
	IRepository<FinancePolicyVersion, Guid> versions,
	IStandardRepository standards,
	IFinanceAcademicScopeAccessService scopeAccess,
	ICurrentTenant currentTenant,
	IPermissionChecker permissionChecker,
	IDataFilter dataFilter,
	FinanceAuditWriter auditWriter,
	IAbpLazyServiceProvider services,
	IAsyncQueryableExecuter asyncExecuter) : ITransientDependency
{
	private const string EditStructure = ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add;

	public async Task<FinancePolicyVersionImpactDto> PreviewAsync(string family, Guid policyId, Guid yearId, int version)
	{
		if (family == "concession")
		{
			// Retired concession attachments cannot be adopted. Only the counts of
			// scoped legacy references are needed by the impact response.
			var query = await GetUsesQueryAsync(family, policyId, yearId);
			var result = new FinancePolicyVersionImpactDto { CurrentVersion = version };
			if (query == null) return result;
			var counts = await asyncExecuter.ToListAsync(query.GroupBy(x => x.IsLocked)
				.Select(x => new { IsLocked = x.Key, Count = x.Count() }));
			result.PublishedFeeStructureCount = counts.Where(x => x.IsLocked).Sum(x => x.Count);
			result.ProtectedDraftCount = counts.Where(x => !x.IsLocked).Sum(x => x.Count);
			return result;
		}
		if (family is "refund" or "collection")
			return await PreviewPinnedUsesAsync(family, policyId, yearId, version);
		var uses = await GetUsesAsync(family, policyId, yearId);
		var pinnedUses = await GetPinnedUsesAsync(uses, family, policyId, yearId);
		var drafts = await GetEditableDraftsAsync(pinnedUses);
		var published = await GetPublishedUsesAsync(pinnedUses);
		var canEditStructures = drafts.Count + published.Count > 0 && await permissionChecker.IsGrantedAsync(EditStructure);
		return new FinancePolicyVersionImpactDto
		{
			CurrentVersion = version,
			DraftFeeStructureCount = drafts.Count,
			PublishedFeeStructureCount = uses.Count(x => x.IsLocked),
			EligiblePublishedFeeStructureCount = published.Count,
			ProtectedDraftCount = uses.Count(x => !x.IsLocked) - drafts.Count,
			CanUpdateDraftUses = drafts.Count > 0 && canEditStructures,
			CanUpdateExistingUses = canEditStructures
		};
	}

	private async Task<FinancePolicyVersionImpactDto> PreviewPinnedUsesAsync(string family, Guid policyId, Guid yearId, int version)
	{
		var query = await GetUsesQueryAsync(family, policyId, yearId);
		var result = new FinancePolicyVersionImpactDto { CurrentVersion = version };
		if (query == null) return result;
		var activeVersions = await GetVersionQueryAsync(family, policyId, yearId);
		var isCollection = family == "collection";
		var uses = await asyncExecuter.ToListAsync(query.Select(x => new
		{
			x.Id, x.IsLocked,
			HasActivePin = activeVersions.Any(v => v.Id == (isCollection ? x.CollectionPolicyVersionId : x.RefundPolicyVersionId))
		}));
		var draftIds = uses.Where(x => !x.IsLocked && x.HasActivePin).Select(x => x.Id).ToArray();
		var assignedIds = await GetAssignedDraftIdsAsync(draftIds);
		var publishedIds = uses.Where(x => x.IsLocked && x.HasActivePin).Select(x => x.Id).ToArray();
		var replaced = await PublishedFeeStructureSelection.GetReplacedIdsAsync(structures, publishedIds);
		result.DraftFeeStructureCount = draftIds.Count(id => !assignedIds.Contains(id));
		result.PublishedFeeStructureCount = uses.Count(x => x.IsLocked);
		result.EligiblePublishedFeeStructureCount = publishedIds.Count(id => !replaced.Contains(id));
		result.ProtectedDraftCount = uses.Count(x => !x.IsLocked) - result.DraftFeeStructureCount;
		var canEdit = result.DraftFeeStructureCount + result.EligiblePublishedFeeStructureCount > 0 &&
			await permissionChecker.IsGrantedAsync(EditStructure);
		result.CanUpdateDraftUses = result.DraftFeeStructureCount > 0 && canEdit;
		result.CanUpdateExistingUses = canEdit;
		return result;
	}

	public static void CheckExpectedVersion(int? expected, int current, bool adoptVersion, string conflictCode)
	{
		if ((adoptVersion && !expected.HasValue) || (expected.HasValue && expected != current))
			throw new BusinessException(conflictCode);
	}

	public async Task EnsureAcademicYearAccessAsync(Guid yearId)
	{
		await GetAcademicYearScopeAsync(yearId);
	}

	public async Task ApplyAsync(string family, Guid policyId, Guid yearId, int version, int? expectedDraftUseCount,
		bool updateExistingUses, int? expectedPublishedUseCount, string? changeReason)
	{
		if (!await permissionChecker.IsGrantedAsync(EditStructure))
			throw new AbpAuthorizationException();

		var activeVersions = await GetVersionQueryAsync(family, policyId, yearId);
		var newVersionId = await asyncExecuter.SingleOrDefaultAsync(activeVersions
			.Where(x => x.VersionNumber == version)
			.Select(x => x.Id));
		if (newVersionId == Guid.Empty)
			throw InvalidUpdate("Only an active policy version can be attached to fee structures.");

		var uses = await GetUsesAsync(family, policyId, yearId);
		var pinnedUses = await GetPinnedUsesAsync(uses, family, policyId, yearId);
		var drafts = await GetEditableDraftsAsync(pinnedUses);
		List<FeeStructure> published = updateExistingUses ? await GetPublishedUsesAsync(pinnedUses) : [];
		if (drafts.Count + published.Count == 0 || drafts.Count != expectedDraftUseCount ||
			(updateExistingUses && published.Count != expectedPublishedUseCount))
			throw InvalidUpdate("Eligible fee structures changed. Review usage again before saving.");
		var reason = changeReason?.Trim();
		if (reason?.Length > 500)
			throw InvalidUpdate("Use a reason of up to 500 characters.");
		if (published.Count > 0 && string.IsNullOrEmpty(reason))
			throw InvalidUpdate("Enter a reason of up to 500 characters to revise published fee structures.");

		foreach (var structure in drafts)
		{
			structure.EnsureNotLocked();
			var previousVersionId = GetPin(structure, family);
			switch (family)
			{
				case "collection": structure.AttachCollectionPolicy(policyId, newVersionId); break;
				case "refund": structure.AttachRefundPolicy(policyId, newVersionId); break;
				case "proration": structure.AttachProrationPolicy(policyId, newVersionId); break;
			}
			await structures.UpdateAsync(structure);
			await auditWriter.WriteAsync(yearId, "fee_structure", structure.Id, structure.Name, FinanceAuditActions.Update,
				"Updated the policy version attached to a draft fee structure.",
				reason: reason,
				context: new { PolicyFamily = family, PolicyId = policyId, PreviousVersionId = previousVersionId, NewVersionId = newVersionId },
				correlationId: $"policy-version-{newVersionId:N}");
		}

		foreach (var structure in published)
			await services.LazyGetRequiredService<FeeStructureAppService>().ApplyPublishedVersionUseAsync(structure.Id,
				candidate => ApplyPublishedVersion(candidate, family, newVersionId), reason!);
	}

	private async Task<List<FeeStructure>> GetUsesAsync(string family, Guid policyId, Guid yearId)
	{
		var query = await GetUsesQueryAsync(family, policyId, yearId);
		if (query == null) return [];
		var rows = await asyncExecuter.ToListAsync(query.OrderBy(x => x.Id));
		// Retired proration values share the columns with explicit pins. The aggregate is the source of truth.
		return family == "proration" ? rows.Where(x => x.GetExplicitProrationPolicyVersionId().HasValue).ToList() : rows;
	}

	private async Task<IQueryable<FeeStructure>?> GetUsesQueryAsync(string family, Guid policyId, Guid yearId)
	{
		var scope = await GetAcademicYearScopeAsync(yearId);
		var tenantId = currentTenant.Id;
		var standardScopes = (await standards.GetQueryableAsync())
			.Where(x => x.TenantId == tenantId && x.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == yearId)
			.Select(x => new StandardScope
			{
				AcademicYearId = x.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId,
				EducationBoardId = x.EducationMediumStage.EducationMedium.EducationBoardId,
				EducationMediumId = x.EducationMediumStage.EducationMediumId,
				EducationMediumStageId = x.EducationMediumStageId,
				StandardId = x.Id,
				DivisionId = null
			});
		var allowedStandards = (await asyncExecuter.ToListAsync(scopeAccess.ApplyScope(standardScopes, scope)))
			.FilterByUserScope(scope).Select(x => x.StandardId!.Value).ToArray();
		if (allowedStandards.Length == 0) return null;
		var allowedMetadata = (await metadata.GetQueryableAsync())
			.Where(x => x.TenantId == tenantId && x.AcademicYearId == yearId).Select(x => x.Id);
		var query = (await structures.GetQueryableAsync())
			.Where(x => x.TenantId == tenantId && Enumerable.Contains(allowedStandards, x.StandardId) &&
				allowedMetadata.Contains(x.FeeStructureMetadataId));
		return family switch
		{
			"collection" => query.Where(x => x.CollectionPolicyId == policyId),
			"concession" => query.Where(x => x.ConcessionPolicyId == policyId),
			"refund" => query.Where(x => x.RefundPolicyId == policyId),
			"proration" => query.Where(x => x.ProrationPolicyId == policyId && x.ProrationPolicyVersionId.HasValue),
			_ => throw new ArgumentOutOfRangeException(nameof(family))
		};
	}

	private async Task<UserScopeContext> GetAcademicYearScopeAsync(Guid yearId)
	{
		var scope = await scopeAccess.GetCurrentUserScopeAsync();
		scopeAccess.EnsureHasAnyAccess(scope);
		if (!scope.IsAdmin && !scope.HasWildcardAcademicYear && !scope.AcademicYearIds.Contains(yearId))
			throw new AbpAuthorizationException();

		return scope;
	}

	private async Task<List<FeeStructure>> GetPinnedUsesAsync(
		List<FeeStructure> uses, string family, Guid policyId, Guid yearId)
	{
		// The live fee structure workspace no longer has a concession attachment.
		if (family == "concession" || uses.Count == 0) return [];
		var activeVersions = await GetVersionQueryAsync(family, policyId, yearId);
		var versionIds = (await asyncExecuter.ToListAsync(activeVersions.Select(x => x.Id))).ToHashSet();
		return uses.Where(x => GetPin(x, family) is Guid id && versionIds.Contains(id)).ToList();
	}

	private async Task<List<FeeStructure>> GetPublishedUsesAsync(List<FeeStructure> pinnedUses) =>
		pinnedUses.Any(x => x.IsLocked)
			? await services.LazyGetRequiredService<FeeStructureAppService>().GetCurrentPublishedUsesAsync(pinnedUses)
			: [];

	private async Task<List<FeeStructure>> GetEditableDraftsAsync(List<FeeStructure> pinnedUses)
	{
		var draft = pinnedUses.Where(x => !x.IsLocked).ToList();
		if (draft.Count == 0) return [];

		var draftIds = draft.Select(x => x.Id).ToArray();
		var assignedIds = await GetAssignedDraftIdsAsync(draftIds);
		return draft.Where(x => !assignedIds.Contains(x.Id)).ToList();
	}

	private async Task<HashSet<Guid>> GetAssignedDraftIdsAsync(Guid[] draftIds)
	{
		if (draftIds.Length == 0) return [];
		var tenantId = currentTenant.Id;
		using (dataFilter.Disable<ISoftDelete>())
		{
			return (await asyncExecuter.ToListAsync((await assignments.GetQueryableAsync())
				.Where(x => x.TenantId == tenantId && Enumerable.Contains(draftIds, x.FeeStructureStandardId))
				.Select(x => x.FeeStructureStandardId).Distinct())).ToHashSet();
		}
	}

	private async Task<IQueryable<FinancePolicyVersion>> GetVersionQueryAsync(string family, Guid policyId, Guid yearId)
	{
		var tenantId = currentTenant.Id;
		return (await versions.GetQueryableAsync()).Where(x =>
			x.TenantId == tenantId && x.PolicyType == family && x.PolicyId == policyId &&
			x.AcademicYearId == yearId && x.Status == "Active");
	}

	private static Guid? GetPin(FeeStructure structure, string family) => family switch
	{
		"collection" => structure.CollectionPolicyVersionId,
		"refund" => structure.RefundPolicyVersionId,
		"proration" => structure.GetExplicitProrationPolicyVersionId(),
		_ => null
	};

	private static void ApplyPublishedVersion(StandardFeeStructureRequest candidate, string family, Guid versionId)
	{
		switch (family)
		{
			case "collection": candidate.CollectionPolicyVersionId = versionId; break;
			case "refund": candidate.RefundPolicyVersionId = versionId; break;
			case "proration": candidate.ProrationPolicyVersionId = versionId; break;
		}
	}

	private static BusinessException InvalidUpdate(string reason) =>
		new BusinessException(FeeStructureErrorCodes.InvalidConfiguration).WithData("Errors", new[] { reason });

	private sealed class StandardScope : IUserScopedEntity
	{
		public Guid? AcademicYearId { get; init; }
		public Guid? EducationBoardId { get; init; }
		public Guid? EducationMediumId { get; init; }
		public Guid? EducationMediumStageId { get; init; }
		public Guid? StandardId { get; init; }
		public Guid? DivisionId { get; init; }
	}
}
