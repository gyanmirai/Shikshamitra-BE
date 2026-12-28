using System;
using FluentValidation;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Records why an employee needs no TDS for the tax year that contains the month.</summary>
public class SalaryTdsDecisionRequest
{
	public string Month { get; set; } = string.Empty;
	public Guid? AcademicYearId { get; set; }
	public Guid EmployeeId { get; set; }
	public string Reason { get; set; } = string.Empty;
}

public class SalaryTdsDecisionRequestValidator : AbstractValidator<SalaryTdsDecisionRequest>
{
	public SalaryTdsDecisionRequestValidator()
	{
		RuleFor(x => x.Month).NotEmpty().MaximumLength(30);
		RuleFor(x => x.EmployeeId).NotEmpty();
		RuleFor(x => x.Reason).NotEmpty().MaximumLength(512);
	}
}
