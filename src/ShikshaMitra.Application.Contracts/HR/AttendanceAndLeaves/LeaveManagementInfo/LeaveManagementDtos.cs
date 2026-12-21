using System;
using System.Collections.Generic;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using EmployeeLeaveStatusType = ShikshaMitra.HR.AttendanceAndLeaves.EmployeeLeaveStatusType;

namespace ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;

public class LeaveManagementGetListInput
{
	public Guid AcademicYearId { get; set; }
	public DateTime? MonthYearAnchor { get; set; }
	public string? Search { get; set; }
	public int Page { get; set; } = 1;
	public int PageSize { get; set; } = 10;
	public bool UseExportBatching { get; set; }
	public EmployeeLeaveStatusType? Status { get; set; }
	public Guid? EmployeeId { get; set; }
	public Guid? LeavePolicyId { get; set; }
	public string? PaidType { get; set; }
}

public class LeaveManagementCalendarInput
{
	public Guid AcademicYearId { get; set; }
	public DateTimeOffset RangeStart { get; set; }
	public DateTimeOffset RangeEnd { get; set; }
	public string? Search { get; set; }
	public int Page { get; set; } = 1;
	public int PageSize { get; set; } = 100;
	public EmployeeLeaveStatusType? Status { get; set; }
	public Guid? LeavePolicyId { get; set; }
	public string? PaidType { get; set; }
}

public class LeaveManagementCalendarResultDto
{
	public int TotalCount { get; set; }
	public List<LeaveManagementCalendarItemDto> Items { get; set; } = new();
}

public class LeaveManagementCalendarItemDto : LeaveShiftCoverageDto
{
	public Guid Id { get; set; }
	public int PublicId { get; set; }
	public Guid EmployeeId { get; set; }
	public Guid? MediumStageId { get; set; }
	public string EmployeeName { get; set; } = string.Empty;
	public string EmployeeCode { get; set; } = string.Empty;
	public string PaidType { get; set; } = string.Empty;
	public DateTime StartDate { get; set; }
	public DateTime EndDate { get; set; }
	public decimal TotalDays { get; set; }
	public bool HalfDay { get; set; }
	public LeaveHalfDaySession? HalfDaySession { get; set; }
	public decimal ApprovedLeaveUnits { get; set; }
	public string Status { get; set; } = string.Empty;
	public string MediumStageName { get; set; } = string.Empty;
}

public class LeaveBalanceListDto
{
	public List<LeaveBalanceItemDto> Items { get; set; } = new();
}

public class LeaveBalanceItemDto
{
	public Guid LeavePolicyId { get; set; }
	public Guid LeavePolicyRuleId { get; set; }
	public string PolicyName { get; set; } = string.Empty;
	public string PaidType { get; set; } = string.Empty;
	public string EntitlementMode { get; set; } = "Limited";
	public int? EntitledDays { get; set; }
	public decimal? AccruedDays { get; set; }
	public decimal CarryForwardDays { get; set; }
	public decimal UsedDays { get; set; }
	public decimal PendingDays { get; set; }
	public decimal? RemainingDays { get; set; }
	public bool IsUnlimited { get; set; }
	public bool AllowNegativeBalance { get; set; }
}

public class LeaveManagementDto : LeaveShiftCoverageDto
{
	public DateTime AppliedDate { get; set; }
	public Guid Id { get; set; }
	public int PublicId { get; set; }
	public Guid EmployeeId { get; set; }
	public string Name { get; set; } = string.Empty;
	public string EmployeeIdentifier { get; set; } = string.Empty;
	public string SubmittedByName { get; set; } = string.Empty;
	public string? SubmittedByEmployeeCode { get; set; }
	public string PaidType { get; set; } = string.Empty;
	public DateTime StartDate { get; set; }
	public DateTime EndDate { get; set; }
	public decimal TotalDays { get; set; }
	public bool HalfDay { get; set; }
	public LeaveHalfDaySession? HalfDaySession { get; set; }
	public decimal ApprovedLeaveUnits { get; set; }
	public string MediumStageName { get; set; } = string.Empty;
	public string Description { get; set; } = string.Empty;
	public string? Remarks { get; set; }
	public string Status { get; set; } = string.Empty;
}

public class PagedLeaveManagementResultDto
{
	public int TotalCount { get; set; }
	public List<LeaveManagementDto> Items { get; set; } = new();
}

public class LeaveRequestDetailsDto : LeaveShiftCoverageDto
{
	public bool CanApprove { get; set; }
	public bool ShiftRelativeHalfDayWritesEnabled { get; set; }
	public Guid Id { get; set; }
	public int PublicId { get; set; }
	public Guid MediumStageId { get; set; }
	public string MediumStageName { get; set; } = string.Empty;
	public Guid EmployeeId { get; set; }
	public string EmployeeName { get; set; } = string.Empty;
	public string EmployeeCode { get; set; } = string.Empty;
	public string SubmittedByName { get; set; } = string.Empty;
	public string? SubmittedByEmployeeCode { get; set; }
	public Guid LeavePolicyId { get; set; }
	public string PaidType { get; set; } = string.Empty;
	public DateTime StartDate { get; set; }
	public DateTime EndDate { get; set; }
	public decimal TotalDays { get; set; }
	public bool HalfDay { get; set; }
	public LeaveHalfDaySession? HalfDaySession { get; set; }
	public decimal ApprovedLeaveUnits { get; set; }
	public string Description { get; set; } = string.Empty;
	public string? AttachmentUrl { get; set; }
	public string? Remarks { get; set; }
	public string Status { get; set; } = string.Empty;
}

public class LeaveRequestCreateDto : LeaveHalfDayConfirmationDto
{
	public Guid? ForEmployeeId { get; set; }
	public string? PaidType { get; set; }
	public DateTime StartDate { get; set; }
	public DateTime EndDate { get; set; }
	public bool HalfDay { get; set; }
	public LeaveHalfDaySession? HalfDaySession { get; set; }
	public string Reason { get; set; } = string.Empty;
}

public class LeaveRequestCreatedDto
{
	public Guid Id { get; set; }
	public int PublicId { get; set; }
	public string Status { get; set; } = string.Empty;
}

public class LeaveRequestDeleteDto
{
	public Guid Id { get; set; }
	public string Message { get; set; } = "Leave request cancelled successfully";
}

public class LeaveApprovalRequestDto : LeaveHalfDayConfirmationDto
{
	public string? Remarks { get; set; }
}

public class LeaveHalfDayConfirmationDto
{
	public string? ShiftHalf { get; set; }
	public DateOnly? ConfirmedDate { get; set; }
	public string? ConfirmedLeaveStart { get; set; }
	public string? ConfirmedLeaveEnd { get; set; }
	public string? ConfirmedExpectedWorkStart { get; set; }
	public string? ConfirmedExpectedWorkEnd { get; set; }
	public string? ConfirmedSchoolTimeZoneId { get; set; }
}

public class LeaveShiftCoverageDto
{
	public string? ShiftHalf { get; set; }
	public string? ApprovedLeaveStart { get; set; }
	public string? ApprovedLeaveEnd { get; set; }
	public string? ApprovedExpectedWorkStart { get; set; }
	public string? ApprovedExpectedWorkEnd { get; set; }
	public string? ApprovedSchoolTimeZoneId { get; set; }
}

public sealed record LeaveHalfDayCapabilityDto(bool ShiftRelativeHalfDayWritesEnabled);

public sealed record LeaveHalfDayPreviewDto(
	DateOnly Date,
	string ShiftHalf,
	string SchoolTimeZoneId,
	string ShiftStart,
	string ShiftEnd,
	string LeaveStart,
	string LeaveEnd,
	string ExpectedWorkStart,
	string ExpectedWorkEnd,
	bool ShiftRelativeHalfDayWritesEnabled);

public class LeaveRejectionRequestDto
{
	public string Remarks { get; set; } = string.Empty;
}

public class LeaveActionResultDto
{
	public Guid Id { get; set; }
	public string Status { get; set; } = string.Empty;
	public string Message { get; set; } = string.Empty;
}

public class LeaveAttachmentDto
{
	public byte[] FileContent { get; set; } = Array.Empty<byte>();
	public string ContentType { get; set; } = "application/octet-stream";
	public string FileName { get; set; } = "attachment";
}
