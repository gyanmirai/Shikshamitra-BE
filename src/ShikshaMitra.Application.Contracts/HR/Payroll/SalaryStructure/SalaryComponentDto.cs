using System;

namespace ShikshaMitra.HR.Payroll.SalaryStructure;

public class SalaryComponentDto
{
	public Guid? Id { get; set; }

	public Guid? ComponentId { get; set; }

	public string Name { get; set; } = string.Empty;

	public decimal? Amount { get; set; }

	public bool IsFixed { get; set; }

	public bool IsTemp { get; set; }
	public bool? UsesMasterValue { get; set; }

	public DateTime? ApplicableMonth { get; set; }
	public string SemanticType { get; set; } = "ORDINARY";
	public Guid? StatutoryRuleId { get; set; }
}
