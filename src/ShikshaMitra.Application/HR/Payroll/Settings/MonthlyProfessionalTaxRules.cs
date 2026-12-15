using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.Settings;

internal static class MonthlyProfessionalTaxRules
{
	public static Task<List<ProfessionalTax>> GetForPayrollMonthAsync(this IRepository<ProfessionalTax, Guid> repository,
		DateTime month, string jurisdiction, Guid? tenantId = null)
	{
		var firstDay = new DateTime(month.Year, month.Month, 1);
		return repository.GetListAsync(rule => (!tenantId.HasValue || rule.TenantId == tenantId) &&
			rule.IsActive && rule.JurisdictionCode == jurisdiction &&
			rule.EffectiveFrom <= firstDay && (!rule.EffectiveTo.HasValue || rule.EffectiveTo.Value >= firstDay));
	}
}
