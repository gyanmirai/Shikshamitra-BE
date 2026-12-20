using System;
using System.Collections.Generic;

namespace ShikshaMitra.HR.Employees.Status;

public class EmployeeStatusUpdateRequest
{
	public int EmployeeStatusType { get; set; }

	public string? Remarks { get; set; }

	public DateOnly? EffectiveDate { get; set; }
}

public class EmployeeStatusUpdateResponse
{
	public string EmployeeId { get; set; } = string.Empty;

	public int? PreviousStatus { get; set; }

	public int CurrentStatus { get; set; }

	public DateTimeOffset UpdatedAt { get; set; }

	public DateOnly? EffectiveDate { get; set; }
}

public class EmployeeStatusDeactivationCheckResponse
{
	public bool CanDeactivate { get; set; }
	public int ActiveDirectReportCount { get; set; }
	public string? LibraryClearanceStatus { get; set; }
	public int? LibraryOutstandingLoanCount { get; set; }
	public int? LibraryOutstandingCustodyCount { get; set; }
}

public class EmployeeActivationReadinessResponse
{
	public bool CanActivate { get; set; }
	public DateTime RequiredMonth { get; set; }
	public Guid? CompensationRevisionId { get; set; }
	public List<string> BlockerCodes { get; set; } = [];
}
