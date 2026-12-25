using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal static class TakeAttendanceDayProjection
{
	internal sealed record EmployeeRow(Guid Id, EmployeeGroupType? EmployeeGroup,
		string? FirstName, string? MiddleName, string? LastName, string? EmployeeCode, string? Department, bool IsOwnAttendance);

	internal sealed record AttendanceRow(Guid EmployeeId, EmployeeAttendanceStatusType StatusType,
		DateTimeOffset? TimeIn, DateTimeOffset? TimeOut, string? Remarks, string? HolidayWorkReason, AttendanceRecordSource Source,
		TimeOnly? SchoolLocalTimeIn, TimeOnly? SchoolLocalTimeOut, bool HasAcceptedEvidence);

	public static List<TakeAttendanceEmployeeRowDto> BuildRows(
		IReadOnlyList<EmployeeRow> employees,
		IReadOnlyDictionary<Guid, AttendanceRow> attendanceByEmployee,
		IReadOnlyDictionary<Guid, ApprovedAttendanceLeaveRow> approvedLeaveByEmployee,
		IReadOnlyDictionary<Guid, EmployeeWorkShift> shifts,
		IReadOnlyDictionary<Guid, AttendanceCaptureRule> captureRules,
		DateTime date,
		IReadOnlyDictionary<Guid, string> holidayByEmployee)
	{
		var items = new List<TakeAttendanceEmployeeRowDto>(employees.Count);
		var dateIso = new DateTimeOffset(date.Date, TimeSpan.Zero).ToString("o");
		foreach (var employee in employees)
		{
			attendanceByEmployee.TryGetValue(employee.Id, out var attendance);
			approvedLeaveByEmployee.TryGetValue(employee.Id, out var approvedLeave);
			shifts.TryGetValue(employee.Id, out var shift);
			var holiday = holidayByEmployee.GetValueOrDefault(employee.Id);
			var rule = captureRules.GetValueOrDefault(employee.Id, new(AttendanceCaptureMode.Integrated, ManualCorrectionAllowed: true));
			var warnings = new List<string>();
			if (attendance != null && approvedLeave is { HasShiftRelativeEvidence: false })
			{
				warnings.Add("Approved leave exists for this date but attendance was manually overridden.");
			}

			items.Add(new TakeAttendanceEmployeeRowDto
			{
				EmployeeId = employee.Id,
				IsOwnAttendance = employee.IsOwnAttendance,
				IsTeaching = employee.EmployeeGroup == EmployeeGroupType.Teaching,
				FullName = FormatName(employee.FirstName, employee.MiddleName, employee.LastName),
				EmployeeCode = employee.EmployeeCode ?? string.Empty,
				Department = employee.Department,
				DateIso = dateIso,
				InTime = attendance?.TimeIn?.ToString("o"),
				OutTime = attendance?.TimeOut?.ToString("o"),
				SchoolLocalTimeIn = FormatClock(attendance?.SchoolLocalTimeIn),
				SchoolLocalTimeOut = FormatClock(attendance?.SchoolLocalTimeOut),
				ShiftName = shift?.ShiftName,
				ShiftStartTime = shift?.StartTime.ToString("HH:mm:ss"),
				ShiftEndTime = shift?.EndTime.ToString("HH:mm:ss"),
				Remarks = attendance?.Remarks,
				CaptureMode = HrPolicyMapping.MapCaptureMode(rule.Mode),
				Source = attendance == null && approvedLeave != null
					? "approved_leave"
					: HrPolicyMapping.MapAttendanceSource(attendance?.Source ?? AttendanceRecordSource.Manual),
				Warnings = warnings,
				Errors = [],
				IsHoliday = holiday != null,
				HolidayName = holiday,
				HolidayReason = holiday == null ? null : $"Holiday: {holiday}",
				HolidayWorkReason = holiday == null ? null : attendance?.HolidayWorkReason,
				IsApprovedLeave = approvedLeave != null,
				ApprovedLeaveId = approvedLeave?.LeaveId,
				ApprovedLeaveKind = approvedLeave == null ? null : approvedLeave.HalfDay ? "HalfDay" : "FullDay",
				ApprovedLeaveLabel = approvedLeave == null ? null : approvedLeave.HalfDay ? "On Leave (Half Day)" : "On Leave",
				ApprovedExpectedWorkStart = FormatClock(approvedLeave?.ApprovedExpectedWorkStart),
				ApprovedExpectedWorkEnd = FormatClock(approvedLeave?.ApprovedExpectedWorkEnd),
				HasApprovedShiftRelativeHalfDay = approvedLeave is
				{
					HalfDay: true, ShiftHalf: not null, ApprovedSchoolTimeZoneId: not null, ApprovedLeaveStart: not null,
					ApprovedLeaveEnd: not null, ApprovedExpectedWorkStart: not null, ApprovedExpectedWorkEnd: not null
				},
				HasSavedAttendance = attendance is not null,
				ManualCorrectionBlocked = rule.BlocksManualChange(attendance is not null),
				RequiresExplicitPunchEdit = attendance?.HasAcceptedEvidence == true || approvedLeave?.HasShiftRelativeEvidence == true,
				Status = attendance == null
					? approvedLeave == null ? TakeAttendanceStatus.NotMarked : TakeAttendanceStatus.OnLeave
					: MapDomainStatus(attendance.StatusType)
			});
		}

		return items;
	}

	private static string? FormatClock(TimeOnly? time) =>
		time?.ToString("HH:mm:ss.FFFFFF", System.Globalization.CultureInfo.InvariantCulture);

	private static TakeAttendanceStatus MapDomainStatus(EmployeeAttendanceStatusType status) =>
		status switch
		{
			EmployeeAttendanceStatusType.Present => TakeAttendanceStatus.Present,
			EmployeeAttendanceStatusType.HalfDayLeave => TakeAttendanceStatus.HalfDay,
			EmployeeAttendanceStatusType.FullDayLeave => TakeAttendanceStatus.Absent,
			_ => TakeAttendanceStatus.NotMarked
		};

	private static string FormatName(string? first, string? middle, string? last)
	{
		var parts = new[] { first, middle, last }.Where(p => !string.IsNullOrWhiteSpace(p));
		return string.Join(" ", parts);
	}
}
