using System;
using System.ComponentModel.DataAnnotations;

namespace ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;

public class LeaveEndEarlyRequestDto
{
	[Required]
	public DateOnly ReturnDate { get; set; }
	[Required]
	[StringLength(500)]
	public string Reason { get; set; } = string.Empty;
}

public class LeaveCreditDecisionRequestDto
{
	[StringLength(500)]
	public string? Remarks { get; set; }
}

public class LeaveEarlyReturnDto
{
	[Required]
	public Guid LeaveId { get; set; }
	/// <summary>The end date before leave ended early.</summary>
	[Required]
	public DateOnly PreviousEndDate { get; set; }
	[Required]
	public DateOnly ReturnDate { get; set; }
	[Required]
	public string Reason { get; set; } = string.Empty;
	/// <summary>Units returned to the balance at once.</summary>
	[Required]
	public decimal RestoredUnits { get; set; }
	/// <summary>Units in a locked payroll month, returned only after a second person approves.</summary>
	[Required]
	public decimal CreditUnits { get; set; }
	[Required]
	public string CreditStatus { get; set; } = string.Empty;
	/// <summary>True when the current user recorded the early return and so cannot approve its credit.</summary>
	[Required]
	public bool RecordedByCurrentUser { get; set; }
	public string? DecisionRemarks { get; set; }
}
