using System;
using System.Collections.Generic;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using EmployeeLeaveStatusType = ShikshaMitra.HR.AttendanceAndLeaves.EmployeeLeaveStatusType;

namespace ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;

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
