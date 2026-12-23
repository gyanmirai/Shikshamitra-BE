using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

// Resolve accepted evidence before applying today's policy. Conflicting leave
// records require review rather than selecting an arbitrary approved window.
internal readonly record struct PayrollDayEvidence(FrozenAttendanceMode? Mode, PayrollCoverageFact? Leave,
	string? Zone, bool Unresolved, bool MayUseCurrentZone, bool RequiresReview)
{
	public bool ApprovedHalf => Mode is FrozenAttendanceMode.ApprovedHalfNoAttendance or
		FrozenAttendanceMode.ApprovedHalfTimed or FrozenAttendanceMode.ApprovedHalfStatusOnly;

	public static PayrollDayEvidence Resolve(DateOnly date, EmployeeAttendance? row, List<PayrollCoverageFact> approvals,
		EmployeeShiftAssignment? assignment, PayrollLeaveUnits? units, string? defaultZone)
	{
		var active = approvals.Where(leave => date >= leave.Start && date <= leave.End).ToList();
		var leave = active.Count == 1 ? active[0] : null;
		var marked = leave?.HasEvidence == true;
		var acceptedHalf = AttendancePunchEditProtection.HasAcceptedHalfDayContext(row);
		var protectedRow = AttendancePunchEditProtection.HasAcceptedAttendanceEvidence(row);
		var mode = CaptureMode(row, protectedRow, acceptedHalf, marked, units);
		var zone = protectedRow ? row!.AcceptedSchoolTimeZoneId : marked ? leave!.Zone : defaultZone;
		var conflicts = active.Count > 1 && active.Any(item => item.HasEvidence) ||
			acceptedHalf && (!marked || !MatchesClaim(row!, leave!, mode)) ||
			marked && row is not null && (!acceptedHalf || !CoverageMatches(leave!, assignment, date)) ||
			mode.HasValue && HrAttendanceTimeZoneStore.TryResolve(zone) is null ||
			marked && protectedRow && !string.Equals(zone, leave!.Zone, StringComparison.Ordinal);
		return new(mode, leave, zone, active.Count > 0 && !marked, !protectedRow && active.Count == 0, conflicts);
	}

	private static FrozenAttendanceMode? CaptureMode(EmployeeAttendance? row, bool protectedRow,
		bool acceptedHalf, bool marked, PayrollLeaveUnits? units)
	{
		if (marked && row is null && units is not null) return FrozenAttendanceMode.ApprovedHalfNoAttendance;
		if (!protectedRow && !(row is not null && marked)) return null;
		if (!acceptedHalf) return FrozenAttendanceMode.CanonicalOrdinary;
		return row!.AcceptedHalfDayCaptureMode switch
		{
			AcceptedHalfDayCaptureMode.Timed => FrozenAttendanceMode.ApprovedHalfTimed,
			AcceptedHalfDayCaptureMode.StatusOnly => FrozenAttendanceMode.ApprovedHalfStatusOnly,
			_ => null
		};
	}

	private static bool MatchesClaim(EmployeeAttendance row, PayrollCoverageFact leave, FrozenAttendanceMode? mode) =>
		row.AcceptedHalfDayLeaveId == leave.Id && row.AcceptedExpectedWorkStart == leave.WorkStart &&
		row.AcceptedExpectedWorkEnd == leave.WorkEnd && row.AcceptedHalfDayOutcome is not null &&
		mode is FrozenAttendanceMode.ApprovedHalfTimed or FrozenAttendanceMode.ApprovedHalfStatusOnly;

	private static bool CoverageMatches(PayrollCoverageFact leave, EmployeeShiftAssignment? assignment, DateOnly date)
	{
		if (assignment == null || leave.Half is null || HrAttendanceTimeZoneStore.TryResolve(leave.Zone) is not { } zone) return false;
		try
		{
			var window = HalfDayLeaveWindowResolver.Resolve(assignment, date, leave.Half.Value, zone);
			return window.LeaveStart == leave.LeaveStart && window.LeaveEnd == leave.LeaveEnd &&
				window.ExpectedWorkStart == leave.WorkStart && window.ExpectedWorkEnd == leave.WorkEnd;
		}
		catch (BusinessException) { return false; }
	}
}
