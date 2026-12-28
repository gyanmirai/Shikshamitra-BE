using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Settings;

namespace ShikshaMitra.HR.Payroll.Templates;

public interface ISalaryTemplateReadStore
{
	Task<IReadOnlyList<SalaryTemplateListEntry>> GetListAsync(bool activeOnly);
	Task<SalaryTemplateComponents> GetComponentsAsync(string excludedDeductionName);
}

public sealed record SalaryTemplateListEntry(
	SalaryStructureTemplate Template,
	SalaryStructureTemplateVersion? Published,
	SalaryStructureTemplateVersion? Latest,
	int VersionCount);

public sealed record SalaryTemplateComponents(
	IReadOnlyList<EarningComponent> Earnings,
	IReadOnlyList<DeductionComponent> Deductions);
