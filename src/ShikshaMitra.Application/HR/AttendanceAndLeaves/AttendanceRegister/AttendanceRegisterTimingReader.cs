using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceRegisterTimingReader(
	IRepository<Employee, Guid> employees,
	IEmployeeLeaveRepository leaves,
	EmployeeShiftResolver shifts,
	HrAttendanceWorkCalendarResolver policies,
	HrAttendanceTimeZoneStore timeZones,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task EnrichAsync(IReadOnlyList<RegisterProjection> rows)
	{
		if (rows.Count == 0) return;

		var ids = rows.Select(row => row.EmployeeId).Distinct().ToList();
		var from = rows.Min(row => row.AttendanceDate);
		var until = rows.Max(row => row.AttendanceDate);
		var employeeRows = await queries.ToListAsync((await employees.GetQueryableAsync()).Where(row => ids.Contains(row.Id)));
		var leaveRows = await queries.ToListAsync((await leaves.GetQueryableAsync())
			.Where(row => ids.Contains(row.EmployeeId) && row.Status == EmployeeLeaveStatusType.Approved &&
				row.StartDateOnly <= until && row.EndDateOnly >= from)
			.Select(row => new DatedApprovedLeave(row.StartDateOnly, row.EndDateOnly, new ApprovedAttendanceLeaveRow(
				row.Id, row.EmployeeId, row.HalfDay, row.StartDate, row.EndDate,
				row.ShiftHalf != null || row.ApprovedLeaveStart != null || row.ApprovedLeaveEnd != null ||
				row.ApprovedExpectedWorkStart != null || row.ApprovedExpectedWorkEnd != null ||
				row.ApprovedSchoolTimeZoneId != null || row.ApprovedShiftAssignmentId != null,
				row.ApprovedSchoolTimeZoneId, row.ApprovedLeaveStart, row.ApprovedLeaveEnd,
				row.ApprovedExpectedWorkStart, row.ApprovedExpectedWorkEnd, row.ShiftHalf))));
		var leaveByEmployee = leaveRows.ToLookup(row => row.Leave.EmployeeId);
		var assignmentByEmployee = (await shifts.LoadAsync(ids, from, until)).ToLookup(row => row.EmployeeId);
		var defaultZone = await timeZones.ReadAsync();
		var weeklyOffsByCalendar = new Dictionary<Guid, IReadOnlyList<int>>();
		using var batch = await policies.BeginReadBatchAsync(employeeRows, from, until);
		foreach (var row in rows)
		{
			var shift = GetSingleAssignment(assignmentByEmployee[row.EmployeeId], row.AttendanceDate);
			var approved = leaveByEmployee.Contains(row.EmployeeId)
				? leaveByEmployee[row.EmployeeId]
					.Where(leave => leave.Start <= row.AttendanceDate && leave.End >= row.AttendanceDate)
					.Select(leave => leave.Leave).ToArray()
				: Array.Empty<ApprovedAttendanceLeaveRow>();
			row.RequiresExplicitPunchEdit = AttendancePunchEditProtection.HasAcceptedAttendanceEvidence(row.Attendance) ||
				approved.Any(leave => leave.HasShiftRelativeEvidence);
			var noWork = row.IsHoliday;
			string? policyIssue = null;
			AttendancePolicy? policy = null;
			if (!noWork && !approved.Any(leave => !leave.HalfDay))
			{
				try
				{
					var resolved = await policies.ResolveAttendanceAsync(row.EmployeeId, row.AttendanceDate.ToDateTime(TimeOnly.MinValue));
					policy = resolved.Policy;
					if (!weeklyOffsByCalendar.TryGetValue(resolved.Calendar.Id, out var customWeeklyOffs))
					{
						customWeeklyOffs = resolved.Calendar.GetCustomWeeklyOffs();
						weeklyOffsByCalendar.Add(resolved.Calendar.Id, customWeeklyOffs);
					}
					noWork = PayrollMonthCalendar.IsWeeklyOff(row.AttendanceDate.DayOfWeek,
						resolved.Calendar.WeeklyOffPattern, customWeeklyOffs);
				}
				catch (BusinessException error)
				{
					policyIssue = error.Code is HRErrorCodes.HrPolicyInvalidWorkCalendar or HRErrorCodes.WorkCalendarPolicyMustBeActive
						? "calendarUnavailable" : "attendancePolicyUnavailable";
				}
				catch (EntityNotFoundException error)
				{
					policyIssue = error.EntityType == typeof(WorkCalendarPolicy) ? "calendarUnavailable" : "attendancePolicyUnavailable";
				}
			}
			row.Timing = AttendanceRegisterTimingCalculator.Calculate(row, shift,
				approved, defaultZone, policy, noWork, policyIssue);
		}
	}

	private static EmployeeShiftAssignment? GetSingleAssignment(IEnumerable<EmployeeShiftAssignment> assignments, DateOnly date)
	{
		EmployeeShiftAssignment? matched = null;
		foreach (var assignment in assignments)
		{
			if (!assignment.Covers(date)) continue;
			if (matched is not null) return null;
			matched = assignment;
		}
		return matched;
	}

	private sealed record DatedApprovedLeave(DateOnly Start, DateOnly End, ApprovedAttendanceLeaveRow Leave);
}
