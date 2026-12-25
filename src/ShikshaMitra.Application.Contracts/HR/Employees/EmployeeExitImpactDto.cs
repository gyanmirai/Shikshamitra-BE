using System;
using System.Collections.Generic;

namespace ShikshaMitra.HR.Employees;

/// <summary>What a last working day would affect. Leave descriptions and salary amounts are left out.</summary>
public class EmployeeExitImpactDto
{
	public DateOnly LastDay { get; set; }
	public int AttendanceAfterLastDayCount { get; set; }
	public DateOnly? FirstAttendanceAfterLastDay { get; set; }
	public DateOnly? LastAttendanceAfterLastDay { get; set; }
	public List<EmployeeExitLeaveDto> Leaves { get; set; } = [];
	public List<EmployeeExitPaidMonthDto> PaidMonths { get; set; } = [];

	/// <summary>The payroll month of a final settlement that a changed exit would withdraw.</summary>
	public string? OpenSettlementMonth { get; set; }

	/// <summary>Locked payroll months whose final settlement a changed exit leaves in place.</summary>
	public List<string> LockedSettlementMonths { get; set; } = [];
}

public class EmployeeExitLeaveDto
{
	public DateOnly StartDate { get; set; }
	public DateOnly EndDate { get; set; }
	public string Status { get; set; } = string.Empty;

	/// <summary>CANCEL, SHORTEN, CREDIT_REVIEW or UNCHANGED.</summary>
	public string Action { get; set; } = string.Empty;
}

public class EmployeeExitPaidMonthDto
{
	public string Month { get; set; } = string.Empty;
	public bool IsPaid { get; set; }

	/// <summary>Last employment day the pay covers. The month end when an older payslip did not record it.</summary>
	public DateOnly? PaidUntil { get; set; }
}
