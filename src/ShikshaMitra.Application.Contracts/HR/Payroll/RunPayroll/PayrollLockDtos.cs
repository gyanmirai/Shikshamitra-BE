using System;
using System.Collections.Generic;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class RunPayrollRequest
{
	public const int MaxSectionReviewOverrideReasonLength = 500;

	public Guid PreviewRunId { get; set; }
	public Guid? OperationId { get; set; }
	public Guid? BankAccountId { get; set; }
	public string Month { get; set; } = string.Empty;

	public Guid? AcademicYearId { get; set; }

	public List<Guid>? EmployeeIds { get; set; }

	public string? SectionReviewOverrideReason { get; set; }
}

public record PayrollFundingOption(Guid Id, string Name, bool IsDefault, decimal? OpeningBalance,
	decimal Credits, decimal Debits, decimal? AvailableBalance);

public class PayrollLockResponse
{
	public string Message { get; set; } = string.Empty;

	public string Month { get; set; } = string.Empty;

	public bool WasAlreadyLocked { get; set; }

	public int EmployeesProcessed { get; set; }

	public int EmployeesSkipped { get; set; }

	public int EmployeesFailed { get; set; }

	public List<string>? Errors { get; set; }
}
