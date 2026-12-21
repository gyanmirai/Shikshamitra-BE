using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class ApprovedHalfDayAttendanceEvaluator(
	EmployeeShiftResolver shifts,
	AttendancePolicyLateArrivalEvaluator lateArrival) : ITransientDependency
{
	internal async Task<HalfDayLeaveWindowResolver.Window> ResolveCurrentWindowAsync(
		Guid employeeId, DateOnly date, ApprovedAttendanceLeaveRow leave, AttendanceSchoolTimeZoneSetting zone)
	{
		var assignment = await shifts.FindAsync(employeeId, date);
		if (assignment is null || leave.ShiftHalf is null || leave.ApprovedLeaveStart is null ||
			leave.ApprovedLeaveEnd is null || leave.ApprovedExpectedWorkStart is null || leave.ApprovedExpectedWorkEnd is null)
			throw CoverageConflict(employeeId, date);

		var window = HalfDayLeaveWindowResolver.Resolve(assignment, date, leave.ShiftHalf.Value, zone.Zone!, zone.Key);
		if (window.LeaveStart != leave.ApprovedLeaveStart || window.LeaveEnd != leave.ApprovedLeaveEnd ||
			window.ExpectedWorkStart != leave.ApprovedExpectedWorkStart || window.ExpectedWorkEnd != leave.ApprovedExpectedWorkEnd)
			throw CoverageConflict(employeeId, date);
		return window;
	}

	internal async Task<(EmployeeAttendanceStatusType Status, ApprovedHalfDayAttendanceOutcome Outcome)> EvaluateAsync(
		HalfDayLeaveWindowResolver.Window window, AttendancePolicy policy,
		AttendancePunchEvidence punchIn, AttendancePunchEvidence punchOut, EmployeeAttendanceStatusType requestedStatus,
		bool statusOnly, IReadOnlyCollection<AttendancePolicyEvaluationPunchContext>? earlier = null)
	{
		if (statusOnly)
			return requestedStatus == EmployeeAttendanceStatusType.FullDayLeave
				? (EmployeeAttendanceStatusType.FullDayLeave, ApprovedHalfDayAttendanceOutcome.ConfirmedAbsent)
				: (EmployeeAttendanceStatusType.HalfDayLeave, ApprovedHalfDayAttendanceOutcome.Worked);

		if (!punchIn.IsPresent && !punchOut.IsPresent)
		{
			if (requestedStatus != EmployeeAttendanceStatusType.FullDayLeave)
				throw new BusinessException(HRErrorCodes.AttendancePolicyEvaluationInvalidPunches);
			return (EmployeeAttendanceStatusType.FullDayLeave, ApprovedHalfDayAttendanceOutcome.ConfirmedAbsent);
		}
		if (!punchIn.IsPresent || !punchOut.IsPresent)
			return (AttendancePolicyWorkedTimeEvaluator.EvaluateMissingPunch(policy).Status, ApprovedHalfDayAttendanceOutcome.Incomplete);

		var start = window.ExpectedWorkStart;
		var end = window.ExpectedWorkEnd;
		var overlapStart = punchIn.SchoolClock!.Value > start ? punchIn.SchoolClock.Value : start;
		var overlapEnd = punchOut.SchoolClock!.Value < end ? punchOut.SchoolClock.Value : end;
		if (overlapEnd <= overlapStart)
			return (EmployeeAttendanceStatusType.FullDayLeave, ApprovedHalfDayAttendanceOutcome.ConfirmedAbsent);

		var percentage = (overlapEnd - overlapStart).TotalMinutes / (end - start).TotalMinutes * 100d;
		var status = percentage >= policy.FullDayThresholdPercentage ? EmployeeAttendanceStatusType.Present
			: percentage >= policy.AbsentThresholdPercentage ? EmployeeAttendanceStatusType.HalfDayLeave
			: EmployeeAttendanceStatusType.FullDayLeave;
		var shift = EmployeeShiftResolver.Snapshot(await shifts.RequireAsync(window.EmployeeId, window.Date));
		status = await lateArrival.EvaluateAsync(window.EmployeeId, window.Date, policy, shift, punchIn.UtcInstant!.Value,
			status, new List<string>(), earlier, CancellationToken.None, punchIn.SchoolClock, start);
		return status == EmployeeAttendanceStatusType.FullDayLeave
			? (EmployeeAttendanceStatusType.FullDayLeave, ApprovedHalfDayAttendanceOutcome.ObservedWorkNoCredit)
			: (EmployeeAttendanceStatusType.HalfDayLeave, ApprovedHalfDayAttendanceOutcome.Worked);
	}

	private static BusinessException CoverageConflict(Guid employeeId, DateOnly date) =>
		new BusinessException(HRErrorCodes.TakeAttendanceApprovedLeaveMutationNotAllowed)
			.WithData("employeeId", employeeId).WithData("attendanceDate", date).WithData("reason", "shiftLeaveConflict");
}
