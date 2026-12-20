using System;
using System.Collections.Generic;
using ShikshaMitra.Common;

namespace ShikshaMitra.HR.Employees;

public class EmployeeStatusResponseDto
{
	public string EmployeeId { get; set; } = string.Empty;

	public EmployeeStatusType? PreviousStatus { get; set; }

	public EmployeeStatusType CurrentStatus { get; set; }

	public DateTimeOffset UpdatedAt { get; set; }

	public DateOnly? EffectiveDate { get; set; }
}

public class EmployeeStatusDeactivationCheckDto
{
	public bool CanDeactivate { get; set; }
	public int ActiveDirectReportCount { get; set; }
	public string? LibraryClearanceStatus { get; set; }
	public int? LibraryOutstandingLoanCount { get; set; }
	public int? LibraryOutstandingCustodyCount { get; set; }
}

public class EmployeeActivationReadinessDto
{
	public bool CanActivate { get; set; }
	public DateTime RequiredMonth { get; set; }
	public Guid? CompensationRevisionId { get; set; }
	public List<string> BlockerCodes { get; set; } = [];
}

