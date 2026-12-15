using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>
/// Lightweight earning/deduction component line item in a payroll preview
/// </summary>
public class RunPayrollComponentItem
{
	public Guid? ComponentId { get; set; }
	public Guid? SourceLineId { get; set; }
	public string? SemanticType { get; set; }
	public decimal? FullMonthAmount { get; set; }
	public string? FormulaType { get; set; }
	public decimal? FormulaValue { get; set; }
	public Guid? BasisComponentId { get; set; }
	public string Name { get; set; } = string.Empty;
	public double Amount { get; set; }
	public string? Description { get; set; }
	public bool IsFixed { get; set; } = true;
	public bool IsTemp { get; set; }
	public string ComponentType { get; set; } = "Fixed";
	public string DependOn { get; set; } = "None";
}
