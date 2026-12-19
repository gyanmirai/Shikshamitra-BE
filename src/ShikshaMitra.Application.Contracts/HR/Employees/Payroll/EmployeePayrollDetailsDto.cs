using System;
using System.Collections.Generic;

namespace ShikshaMitra.HR.Employees.Payroll;

public class EmployeePayrollDetailsDto
{
	public string EmployeeId { get; set; } = string.Empty;

	public PayrollDetailsDto PayrollDetails { get; set; } = new();

	public List<PayrollComponentDto> Earnings { get; set; } = new();

	public List<PayrollComponentDto> Deductions { get; set; } = new();
}

public class PayrollDetailsDto
{
	public string? BankName { get; set; }

	public string? BranchName { get; set; }

	public string? AccountHolderName { get; set; }

	public string? AccountNumber { get; set; }

	public string? IfscCode { get; set; }

	public string? PfRule { get; set; }

	public string? EpfNumber { get; set; }

	public string? UanNumber { get; set; }

	public string? PunchId { get; set; }

	public decimal? TotalWorkingHourPerMonth { get; set; }
}

public class PayrollComponentDto
{
	public string Name { get; set; } = string.Empty;

	public string? Description { get; set; }

	public decimal Amount { get; set; }

	public bool IsFixed { get; set; }

	public bool IsTemp { get; set; }

	public SalaryComponentType ComponentType { get; set; }

	public SalaryComponentDependency? DependOn { get; set; }
}



