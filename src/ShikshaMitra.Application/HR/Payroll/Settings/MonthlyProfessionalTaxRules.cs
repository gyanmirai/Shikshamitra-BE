using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.Settings;

internal static class MonthlyProfessionalTaxRules
{
	public static Task<List<ProfessionalTax>> GetForPayrollMonthAsync(this IRepository<ProfessionalTax, Guid> repository,
		DateTime month, string jurisdiction)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(jurisdiction);
		return repository.GetEffectiveSlabsAsync(month, jurisdiction);
	}

	public static async Task<Dictionary<string, IReadOnlyList<ProfessionalTax>>> GetByJurisdictionAsync(
		this IRepository<ProfessionalTax, Guid> repository, DateTime month, Guid? tenantId = null)
	{
		var rules = await repository.GetEffectiveSlabsAsync(month, null, tenantId);
		return rules.GroupBy(x => x.JurisdictionCode).ToDictionary(x => x.Key, x => (IReadOnlyList<ProfessionalTax>)x.ToList());
	}

	private static Task<List<ProfessionalTax>> GetEffectiveSlabsAsync(this IRepository<ProfessionalTax, Guid> repository,
		DateTime month, string? jurisdiction, Guid? tenantId = null)
	{
		var firstDay = new DateTime(month.Year, month.Month, 1);
		return repository.GetListAsync(rule => (!tenantId.HasValue || rule.TenantId == tenantId) &&
			rule.IsActive && (jurisdiction == null || rule.JurisdictionCode == jurisdiction) &&
			rule.EffectiveFrom <= firstDay && (!rule.EffectiveTo.HasValue || rule.EffectiveTo.Value >= firstDay));
	}
}
