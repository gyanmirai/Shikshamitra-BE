using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.Statutory;

/// <summary>Resolve the same period and precedence for salary templates, impact previews and payroll.</summary>
public class PayrollWageTreatmentReader(IRepository<PayrollComponentStatutoryTreatment, Guid> treatments) : ITransientDependency
{
	internal async Task<Dictionary<Guid, StatutoryWageTreatment>> ReadAsync(DateTime period, EsiPayrollConfiguration? configuration) =>
		(await ReadWithEvidenceAsync(period, configuration)).Treatments;

	internal async Task<(Dictionary<Guid, StatutoryWageTreatment> Treatments, List<PayrollComponentStatutoryTreatment> Evidence)>
		ReadWithEvidenceAsync(DateTime period, EsiPayrollConfiguration? configuration)
	{
		var month = new DateTime(period.Year, period.Month, 1);
		var effective = await treatments.GetListAsync(x =>
			x.SchemeCode == StatutorySchemeCodes.EmployeeStateInsurance && x.EffectiveFrom <= month &&
			(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= month));
		var result = effective.GroupBy(x => x.ComponentId).ToDictionary(x => x.Key,
			x => x.OrderByDescending(t => t.EffectiveFrom).First().Treatment);
		if (configuration != null)
			foreach (var entry in configuration.GetTreatments()) result[entry.Key] = entry.Value;
		return (result, effective);
	}
}
