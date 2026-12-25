using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendancePolicyLateArrivalEvaluator;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

// Snapshot the old arrival before mutating the tracked row. Pending inserts may not be queryable yet.
internal sealed record AttendancePunchChange(EmployeeAttendance Row, AttendancePolicyEvaluationPunchContext? Before)
{
	internal static AttendancePolicyEvaluationPunchContext? Capture(EmployeeAttendance? row) =>
		row == null ? null : AttendancePolicyEvaluationPunchContext.From(row);

	internal bool ArrivalChanged => (Before ?? new(Row.AttendanceDate, null)) != Capture(Row);
}

public sealed class AttendanceLatePenaltyReconciler(
	IEmployeeAttendanceRepository attendance,
	IRepository<Employee, Guid> employees,
	StaffHolidayReader staffHolidays,
	EmployeeShiftResolver shifts,
	HrAttendanceWorkCalendarResolver policies,
	TakeAttendanceAccessService access,
	AttendancePayrollWriteGuard writeGuard,
	TakeAttendanceTeacherAvailabilitySyncService availability,
	HrAuditWriter audit) : ITransientDependency
{
	internal async Task ReconcileAsync(List<AttendancePunchChange> changes, string? reason = null)
	{
		foreach (var group in changes.GroupBy(c => new DateOnly(c.Row.AttendanceDate.Year, c.Row.AttendanceDate.Month, 1)))
		{
			var firstChanges = group.Where(c => c.ArrivalChanged).GroupBy(c => c.Row.EmployeeId)
				.ToDictionary(g => g.Key, g => g.Min(c => c.Row.AttendanceDate));
			if (firstChanges.Count == 0) continue;
			var start = group.Key;
			var end = start.AddMonths(1).AddDays(-1);
			var ids = firstChanges.Keys.ToArray();
			var earliest = firstChanges.Values.Min();
			// Normal append-only saves have no later punches. Avoid loading a month's staff records for them.
			if (earliest == end || (!group.Any(c => c.Row.AttendanceDate > earliest && c.Row.SchoolLocalTimeIn.HasValue) &&
				!await attendance.AnyAsync(x => Enumerable.Contains(ids, x.EmployeeId) &&
					x.AttendanceDate > earliest && x.AttendanceDate <= end &&
					x.SchoolLocalTimeIn.HasValue && x.SchoolLocalTimeOut.HasValue))) continue;
			var rows = (await attendance.GetListAsync(x => Enumerable.Contains(ids, x.EmployeeId) &&
				x.AttendanceDate >= start && x.AttendanceDate <= end && (x.TimeIn.HasValue || x.SchoolLocalTimeIn.HasValue)))
				.ToDictionary(x => (x.EmployeeId, x.AttendanceDate));
			var changesByDay = group.ToDictionary(c => (c.Row.EmployeeId, c.Row.AttendanceDate));
			foreach (var (key, change) in changesByDay)
				if (firstChanges.ContainsKey(key.EmployeeId)) rows[key] = change.Row;

			await staffHolidays.MarkEndedHolidayWorkAsync(rows.Values);
			var candidates = rows.Values.Where(row => !row.IsHolidayWork && row.AttendanceDate > firstChanges[row.EmployeeId] &&
				row.SchoolLocalTimeIn.HasValue && row.SchoolLocalTimeOut > row.SchoolLocalTimeIn &&
				row.ResolvedPunchOutUtc > row.ResolvedPunchInUtc).ToList();
			if (candidates.Count == 0) continue;
			var staffIds = candidates.Select(x => x.EmployeeId).Distinct().ToArray();
			var staff = await employees.GetListAsync(x => Enumerable.Contains(staffIds, x.Id));
			var staffById = staff.ToDictionary(x => x.Id);
			var assignments = (await shifts.LoadAsync(staffIds, start, end)).ToLookup(x => x.EmployeeId);
			var histories = rows.Values.ToLookup(x => x.EmployeeId);
			using var batch = await policies.BeginReadBatchAsync(staff, start, end);
			var adjustments = new List<Adjustment>();
			foreach (var row in candidates)
			{
				var policy = (await policies.ResolveAttendanceAsync(row.EmployeeId, row.AttendanceDate.ToDateTime(TimeOnly.MinValue))).Policy;
				if (PenaltyStatus(policy) is not { } penalty || policy.CaptureMode == AttendanceCaptureMode.ManualStatus) continue;
				var schedule = assignments[row.EmployeeId];
				if (!IsLate(AttendancePunchChange.Capture(row), policy.GraceTime, schedule)) continue;

				var prior = 0;
				var updated = 0;
				foreach (var earlier in histories[row.EmployeeId].Where(x => x.AttendanceDate < row.AttendanceDate))
				{
					var after = AttendancePunchChange.Capture(earlier);
					var before = changesByDay.TryGetValue((earlier.EmployeeId, earlier.AttendanceDate), out var change) ? change.Before : after;
					if (IsLate(before, policy.GraceTime, schedule)) prior++;
					if (IsLate(after, policy.GraceTime, schedule)) updated++;
				}
				var trigger = Trigger(policy);
				var penalized = updated + 1 >= trigger;
				if (penalized == (prior + 1 >= trigger) && !changesByDay.ContainsKey((row.EmployeeId, row.AttendanceDate))) continue;
				var next = Evaluate(row, policy, schedule, penalized ? penalty : null);
				if (next.Status != row.StatusType || next.Outcome != row.AcceptedHalfDayOutcome) adjustments.Add(next);
			}

			if (adjustments.Count == 0) continue;
			var scope = await access.EnsureCanOperateAttendanceAsync();
			foreach (var adjustment in adjustments)
				await access.EnsureEmployeeScopeAllowedAsync(scope, adjustment.Row.EducationMediumStageId);
			await writeGuard.EnsureEditableUnderFenceAsync(adjustments.Select(a => (a.Row.EmployeeId, a.Row.AttendanceDate)));
			foreach (var (row, status, outcome) in adjustments)
			{
				var before = new { row.StatusType, row.AcceptedHalfDayOutcome };
				row.StatusType = status;
				row.AcceptedHalfDayOutcome = outcome;
				await audit.WriteAsync(null, "employee_attendance", row.Id, $"{row.EmployeeId}:{row.AttendanceDate:yyyy-MM-dd}",
					"adjusted", "Recalculated the late arrival penalty after an earlier attendance change.",
					reason: staffById[row.EmployeeId].UserId == scope.UserId ? reason : null,
					changedFields: HrAuditWriter.Diff(before, new { row.StatusType, row.AcceptedHalfDayOutcome }),
					context: new { row.EmployeeId, row.AttendanceDate });
				await availability.SyncAsync(new TakeAttendanceSavedEntry(staffById[row.EmployeeId], row));
			}
		}
	}

	private static bool IsLate(AttendancePolicyEvaluationPunchContext? punch, int grace, IEnumerable<EmployeeShiftAssignment> schedule)
	{
		if (punch is null || ArrivalClock(punch.SchoolLocalArrival, punch.TimeIn) is not { } time) return false;
		var start = punch.AcceptedExpectedStart ?? RequireShift(schedule, punch.AttendanceDate).StartTime;
		return ExceedsGrace(time, start, grace);
	}

	private static EmployeeShiftAssignment RequireShift(IEnumerable<EmployeeShiftAssignment> schedule, DateOnly date) =>
		schedule.SingleOrDefault(x => x.Covers(date)) ?? throw new BusinessException(HRErrorCodes.ShiftAssignmentMissing);

	private sealed record Adjustment(EmployeeAttendance Row, EmployeeAttendanceStatusType Status, ApprovedHalfDayAttendanceOutcome? Outcome);

	private static Adjustment Evaluate(EmployeeAttendance row, AttendancePolicy policy, IEnumerable<EmployeeShiftAssignment> schedule,
		EmployeeAttendanceStatusType? penalty)
	{
		double worked;
		double expected;
		var halfDay = row.AcceptedHalfDayCaptureMode == AcceptedHalfDayCaptureMode.Timed;
		if (halfDay)
		{
			if (row.AcceptedExpectedWorkStart is not { } start || row.AcceptedExpectedWorkEnd is not { } end || end <= start)
				throw new BusinessException(HRErrorCodes.TakeAttendanceApprovedLeaveMutationNotAllowed);
			var from = row.SchoolLocalTimeIn > start ? row.SchoolLocalTimeIn.Value : start;
			var to = row.SchoolLocalTimeOut < end ? row.SchoolLocalTimeOut.Value : end;
			if (to <= from) return new(row, EmployeeAttendanceStatusType.FullDayLeave, ApprovedHalfDayAttendanceOutcome.ConfirmedAbsent);
			worked = (to - from).TotalMinutes;
			expected = (end - start).TotalMinutes;
		}
		else
		{
			var shift = RequireShift(schedule, row.AttendanceDate);
			worked = (row.ResolvedPunchOutUtc!.Value - row.ResolvedPunchInUtc!.Value).TotalMinutes;
			expected = (shift.EndTime - shift.StartTime).TotalMinutes;
		}
		var status = AttendancePolicyWorkedTimeEvaluator.StatusForPercentage(policy, worked / expected * 100d);
		if (penalty.HasValue && GetStatusSeverity(penalty.Value) > GetStatusSeverity(status)) status = penalty.Value;
		if (!halfDay) return new(row, status, null);
		return status == EmployeeAttendanceStatusType.FullDayLeave
			? new(row, status, ApprovedHalfDayAttendanceOutcome.ObservedWorkNoCredit)
			: new(row, EmployeeAttendanceStatusType.HalfDayLeave, ApprovedHalfDayAttendanceOutcome.Worked);
	}
}
