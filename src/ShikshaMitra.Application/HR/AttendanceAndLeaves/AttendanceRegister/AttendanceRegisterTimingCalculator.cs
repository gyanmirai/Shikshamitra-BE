using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal static class AttendanceRegisterTimingCalculator
{
	public static AttendanceRegisterTimingDto Calculate(RegisterProjection row, EmployeeShiftAssignment? shift,
		IReadOnlyList<ApprovedAttendanceLeaveRow> approved, AttendanceSchoolTimeZoneSetting defaultZone,
		AttendancePolicy? policy, bool noWork, string? policyIssue)
	{
		var attendance = row.Attendance;
		var leave = approved.Count == 1 ? approved[0] : null;
		var savedAttendanceZone = AttendancePunchEditProtection.HasAcceptedAttendanceEvidence(attendance);
		var savedLeaveZone = leave?.HasShiftRelativeEvidence == true;
		var (zone, zoneIssue) = ResolveZone(savedAttendanceZone, attendance?.AcceptedSchoolTimeZoneId,
			savedLeaveZone, leave?.ApprovedSchoolTimeZoneId, defaultZone);
		var arrival = new AttendancePunchEvidence(attendance?.TimeIn, attendance?.SchoolLocalTimeIn, attendance?.ResolvedPunchInUtc);
		var departure = new AttendancePunchEvidence(attendance?.TimeOut, attendance?.SchoolLocalTimeOut, attendance?.ResolvedPunchOutUtc);
		var hasCompletePair = arrival.IsCanonical && departure.IsCanonical;
		var validElapsed = hasCompletePair && departure.UtcInstant > arrival.UtcInstant;
		var result = new AttendanceRegisterTimingDto
		{
			AcceptedSchoolTimeZoneId = savedAttendanceZone ? attendance?.AcceptedSchoolTimeZoneId : leave?.ApprovedSchoolTimeZoneId,
			AttendanceTimeZoneIssue = zoneIssue,
			ScheduledStart = ClockText(shift?.StartTime),
			ScheduledEnd = ClockText(shift?.EndTime),
			ApprovedLeaveStart = ClockText(leave?.ApprovedLeaveStart),
			ApprovedLeaveEnd = ClockText(leave?.ApprovedLeaveEnd),
			SchoolLocalTimeIn = ClockText(arrival.SchoolClock),
			SchoolLocalTimeOut = ClockText(departure.SchoolClock),
			ElapsedPunchSeconds = validElapsed ? Seconds((departure.UtcInstant!.Value - arrival.UtcInstant!.Value).Ticks) : null,
			AttendanceCoverageReviewRequired = NeedsCoverageReview(row, leave) ||
				attendance is not null && zoneIssue is not null && (savedAttendanceZone || savedLeaveZone)
		};
		var fullDayLeave = approved.Any(item => !item.HalfDay);
		if (fullDayLeave || noWork)
			return Reason(ApplyNonWorkingDay(result, shift, attendance is not null && savedLeaveZone ? leave : null, fullDayLeave));
		if (approved.Count > 0 && !savedLeaveZone)
			return Reason("legacyHalfDayUnresolved");
		if (shift is null || shift.EndTime <= shift.StartTime)
		{
			result.AttendanceCoverageReviewRequired |= attendance is not null && savedLeaveZone;
			return Reason(savedLeaveZone ? "shiftLeaveConflict" : "shiftUnavailable");
		}

		if (savedLeaveZone && zoneIssue is not null) return Reason(zoneIssue);
		var (start, end, issue) = WorkWindow(shift, row.AttendanceDate, savedLeaveZone ? leave : null, zone, result);
		if (issue is not null) return Reason(issue);
		if (policy is null) return Reason(policyIssue ?? "attendancePolicyUnavailable");
		return Reason(ApplyWorkingDay(row, result, policy, start, end, arrival, departure, zone));

		AttendanceRegisterTimingDto Reason(string reason)
		{
			result.Reason = reason;
			return result;
		}
	}

	private static string ApplyNonWorkingDay(AttendanceRegisterTimingDto result, EmployeeShiftAssignment? shift,
		ApprovedAttendanceLeaveRow? recordedLeave, bool fullDayLeave)
	{
		if (recordedLeave?.ShiftHalf is { } half)
		{
			result.AttendanceCoverageReviewRequired |= half == LeaveShiftHalf.First
				? shift?.StartTime != recordedLeave.ApprovedLeaveStart || shift?.EndTime != recordedLeave.ApprovedExpectedWorkEnd
				: shift?.StartTime != recordedLeave.ApprovedExpectedWorkStart || shift?.EndTime != recordedLeave.ApprovedLeaveEnd;
		}
		result.CountedMissedSeconds = 0;
		return fullDayLeave ? "approvedFullDayLeave" : "noScheduledWork";
	}

	private static string ApplyWorkingDay(RegisterProjection row, AttendanceRegisterTimingDto result, AttendancePolicy policy,
		TimeOnly start, TimeOnly end, AttendancePunchEvidence arrival, AttendancePunchEvidence departure, TimeZoneInfo? zone)
	{
		var hasCompletePair = arrival.IsCanonical && departure.IsCanonical;
		result.EarlyExitState = policy.EarlyExitEnabled ? "enabled" : "disabled";
		if (zone is not null && BoundariesUsable(zone, row.AttendanceDate, start, end))
		{
			result.ExpectedStart = ClockText(start);
			result.ExpectedEnd = ClockText(end);
		}
		if (result.AttendanceTimeZoneIssue is { } issue) return issue;
		if (arrival.IsPartial || departure.IsPartial || hasCompletePair && result.ElapsedPunchSeconds is null)
			return "punchInvalid";
		if (result.ExpectedStart is null || hasCompletePair && departure.SchoolClock <= arrival.SchoolClock) return "scheduledClockUnavailable";
		if (row.Attendance?.AcceptedHalfDayCaptureMode == AcceptedHalfDayCaptureMode.StatusOnly ||
			row.Attendance?.AcceptedHalfDayCaptureMode is null && row.CaptureMode == AttendanceCaptureMode.ManualStatus &&
			!arrival.IsPresent && !departure.IsPresent)
			return "statusOnlyTimingUnavailable";
		if (!arrival.IsPresent && !departure.IsPresent)
			return "punchMissing";

		return ApplyPunches(result, policy, start, end, arrival, departure);
	}

	private static (TimeZoneInfo? Zone, string? Issue) ResolveZone(bool savedAttendanceZone, string? attendanceId,
		bool savedLeaveZone, string? leaveId, AttendanceSchoolTimeZoneSetting defaultZone)
	{
		var attendanceZone = savedAttendanceZone ? HrAttendanceTimeZoneStore.TryResolve(attendanceId) : null;
		var leaveZone = savedLeaveZone ? HrAttendanceTimeZoneStore.TryResolve(leaveId) : null;
		var zone = savedLeaveZone ? leaveZone : savedAttendanceZone ? attendanceZone : defaultZone.Zone;
		var zoneIssue = (savedAttendanceZone && attendanceZone is null) || (savedLeaveZone && leaveZone is null) ||
			(!savedAttendanceZone && !savedLeaveZone && defaultZone.Zone is null) ? "attendanceTimeZoneUnavailable"
			: savedAttendanceZone && savedLeaveZone && !string.Equals(attendanceId, leaveId, StringComparison.Ordinal) ? "attendanceTimeZoneConflict" : null;
		return (zone, zoneIssue);
	}

	private static (TimeOnly Start, TimeOnly End, string? Issue) WorkWindow(EmployeeShiftAssignment shift,
		DateOnly date, ApprovedAttendanceLeaveRow? leave, TimeZoneInfo? zone, AttendanceRegisterTimingDto result)
	{
		if (leave is null) return (shift.StartTime, shift.EndTime, null);
		if (leave.ShiftHalf is null) return (default, default, "shiftLeaveConflict");
		HalfDayLeaveWindowResolver.Window current;
		try
		{
			current = HalfDayLeaveWindowResolver.Resolve(shift, date, leave.ShiftHalf.Value, zone!);
		}
		catch (BusinessException)
		{
			return (default, default, "scheduledClockUnavailable");
		}
		if (current.LeaveStart != leave.ApprovedLeaveStart || current.LeaveEnd != leave.ApprovedLeaveEnd ||
			current.ExpectedWorkStart != leave.ApprovedExpectedWorkStart || current.ExpectedWorkEnd != leave.ApprovedExpectedWorkEnd)
		{
			result.AttendanceCoverageReviewRequired = true;
			return (default, default, "shiftLeaveConflict");
		}
		return (current.ExpectedWorkStart, current.ExpectedWorkEnd, null);
	}

	private static string ApplyPunches(AttendanceRegisterTimingDto result, AttendancePolicy policy, TimeOnly start,
		TimeOnly end, AttendancePunchEvidence arrival, AttendancePunchEvidence departure)
	{
		var expectedTicks = end.Ticks - start.Ticks;
		if (arrival.IsCanonical)
		{
			result.UncoveredStartSeconds = Seconds(Math.Clamp(arrival.SchoolClock!.Value.Ticks - start.Ticks, 0, expectedTicks));
			result.CountedLateSeconds = result.UncoveredStartSeconds > policy.GraceTime * 60m ? result.UncoveredStartSeconds : 0;
		}
		if (departure.IsCanonical)
		{
			result.UncoveredEndSeconds = Seconds(Math.Clamp(end.Ticks - departure.SchoolClock!.Value.Ticks, 0, expectedTicks));
			result.CountedEarlySeconds = policy.EarlyExitEnabled && result.UncoveredEndSeconds > policy.EarlyExitGraceTime * 60m
				? result.UncoveredEndSeconds : 0;
		}
		if (arrival.IsPresent && !arrival.IsCanonical || departure.IsPresent && !departure.IsCanonical)
			return "canonicalPunchEvidenceUnavailable";
		if (!arrival.IsCanonical || !departure.IsCanonical) return "punchIncomplete";

		var coveredTicks = Math.Min(end.Ticks, departure.SchoolClock!.Value.Ticks) - Math.Max(start.Ticks, arrival.SchoolClock!.Value.Ticks);
		result.CoveredScheduledSeconds = Seconds(Math.Max(0, coveredTicks));
		result.CountedMissedSeconds = result.CountedLateSeconds + result.CountedEarlySeconds;
		return "timingAvailable";
	}

	private static bool NeedsCoverageReview(RegisterProjection row, ApprovedAttendanceLeaveRow? leave)
	{
		if (row.Attendance is not { } attendance) return false;
		return leave?.HasShiftRelativeEvidence == true
			? attendance.AcceptedHalfDayLeaveId != leave.LeaveId || attendance.AcceptedExpectedWorkStart != leave.ApprovedExpectedWorkStart ||
				attendance.AcceptedExpectedWorkEnd != leave.ApprovedExpectedWorkEnd || attendance.AcceptedHalfDayOutcome is null ||
				attendance.AcceptedHalfDayCaptureMode is null
			: AttendancePunchEditProtection.HasAcceptedHalfDayContext(attendance);
	}

	private static bool BoundariesUsable(TimeZoneInfo zone, DateOnly date, TimeOnly start, TimeOnly end)
	{
		var localStart = date.ToDateTime(start);
		var localEnd = date.ToDateTime(end);
		return !zone.IsInvalidTime(localStart) && !zone.IsAmbiguousTime(localStart) &&
			!zone.IsInvalidTime(localEnd) && !zone.IsAmbiguousTime(localEnd);
	}

	private static string? ClockText(TimeOnly? value) => value?.ToString("HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture);
	private static decimal Seconds(long ticks) => ticks / (decimal)TimeSpan.TicksPerSecond;
}
