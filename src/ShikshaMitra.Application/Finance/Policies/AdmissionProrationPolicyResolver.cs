using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Finance.Policies;

/// <summary>Shared academic-year default for Admission preparation and Finance structure assignment.</summary>
public class AdmissionProrationPolicyResolver(IRepository<ProrationPolicy, Guid> policies,
	IRepository<FinancePolicyVersion, Guid> versions, IRepository<FeeStructure, Guid> structures, ICurrentTenant tenant) : ITransientDependency
{
	public async Task<FinancePolicyVersion?> ResolveAsync(Guid year, Guid? structureId = null) =>
		(await ResolveWithSourceAsync(year, structureId)).Version;

	public async Task<(FinancePolicyVersion? Version, string Source)> ResolveWithSourceAsync(Guid year, Guid? structureId)
	{
		if (structureId is { } id)
		{
			using var tracking = structures.DisableTracking();
			var structure = await structures.FindAsync(x => x.Id == id && x.TenantId == tenant.Id);
			if (structure?.GetExplicitProrationPolicyVersionId() is { } versionId)
			{
				var attached = await versions.FindAsync(x => x.Id == versionId && x.TenantId == tenant.Id &&
					x.AcademicYearId == year && x.PolicyId == structure.ProrationPolicyId &&
					x.PolicyType == "proration" && x.Status == "Active")
					?? throw new BusinessException(ProrationPolicyErrorCodes.PolicyVersionMissing);
				return (attached, "FeeStructure");
			}
		}

		return (await ResolveYearDefaultAsync(year), "FinanceDefault");
	}

	internal async Task<Dictionary<Guid, FinancePolicyVersion?>> ResolveForStructuresAsync(Guid year, IReadOnlyList<FeeStructure> selectedStructures)
	{
		if (selectedStructures.Any(structure => structure.TenantId != tenant.Id))
			throw new BusinessException(ProrationPolicyErrorCodes.PolicyVersionMissing);
		if (selectedStructures.Count == 0) return [];
		var versionIds = selectedStructures.Select(structure => structure.GetExplicitProrationPolicyVersionId())
			.OfType<Guid>().Distinct().ToArray();
		using var tracking = versions.DisableTracking();
		var attached = versionIds.Length == 0 ? [] : await versions.GetListAsync(version =>
			Enumerable.Contains(versionIds, version.Id) && version.TenantId == tenant.Id && version.AcademicYearId == year &&
			version.PolicyType == "proration" && version.Status == "Active");
		var defaultVersion = selectedStructures.Any(structure => !structure.GetExplicitProrationPolicyVersionId().HasValue)
			? await ResolveYearDefaultAsync(year) : null;
		var result = new Dictionary<Guid, FinancePolicyVersion?>();
		foreach (var structure in selectedStructures)
		{
			var versionId = structure.GetExplicitProrationPolicyVersionId();
			result[structure.Id] = versionId.HasValue
				? attached.SingleOrDefault(version => version.Id == versionId && version.PolicyId == structure.ProrationPolicyId)
					?? throw new BusinessException(ProrationPolicyErrorCodes.PolicyVersionMissing)
				: defaultVersion;
		}
		return result;
	}

	private async Task<FinancePolicyVersion?> ResolveYearDefaultAsync(Guid year)
	{
		var defaults = await policies.GetListAsync(x => x.TenantId == tenant.Id && x.AcademicYearId == year && x.IsDefault && x.Status == ProrationPolicyStatus.Active);
		if (defaults.Count == 0) return null;
		if (defaults.Count != 1) throw new BusinessException(ProrationPolicyErrorCodes.PolicyAmbiguous);
		var policy = defaults[0];
		return await versions.FindAsync(x => x.TenantId == tenant.Id && x.AcademicYearId == year && x.PolicyId == policy.Id && x.PolicyType == "proration" && x.VersionNumber == policy.Version && x.Status == "Active")
			?? throw new BusinessException(ProrationPolicyErrorCodes.PolicyVersionMissing);
	}

	public async Task<List<FinancePolicyVersion>> GetActiveVersionsAsync(Guid year)
	{
		var active = await policies.GetListAsync(x => x.TenantId == tenant.Id && x.AcademicYearId == year && x.Status == ProrationPolicyStatus.Active);
		var result = new List<FinancePolicyVersion>();
		foreach (var policy in active)
		{
			var version = await versions.FindAsync(x => x.TenantId == tenant.Id && x.AcademicYearId == year &&
				x.PolicyId == policy.Id && x.PolicyType == "proration" && x.VersionNumber == policy.Version && x.Status == "Active");
			if (version != null) result.Add(version);
		}
		return result.OrderBy(x => x.PolicyName).ToList();
	}

	public async Task<FinancePolicyVersion> ResolveActiveVersionAsync(Guid year, Guid versionId)
	{
		var version = await versions.FindAsync(x => x.TenantId == tenant.Id && x.Id == versionId &&
			x.AcademicYearId == year && x.PolicyType == "proration" && x.Status == "Active")
			?? throw new BusinessException(ProrationPolicyErrorCodes.PolicyVersionMissing);
		var policy = await policies.FindAsync(x => x.TenantId == tenant.Id && x.Id == version.PolicyId &&
			x.AcademicYearId == year && x.Status == ProrationPolicyStatus.Active);
		if (policy == null || policy.Version != version.VersionNumber)
			throw new BusinessException(ProrationPolicyErrorCodes.PolicyVersionMissing);
		return version;
	}
}
