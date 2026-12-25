using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Employees;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegisterProjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterRowReader
{
	private async Task<RegisterSummaries> LoadSummariesAsync(IQueryable<EmployeeAttendance> query,
		Dictionary<Guid, EmployeeProjection> employees, List<DateOnly> dates,
		Dictionary<(Guid, DateOnly), RegisterCalendarDay> calendar)
	{
		var ids = employees.Keys.ToArray();
		var first = dates[0];
		// The unique tenant/employee/day key gives one status per marked day. Keep only
		// the first day's display stage and the dates that need a capture policy lookup.
		var counts = await asyncExecuter.ToListAsync(query.Where(p => Enumerable.Contains(ids, p.EmployeeId))
			.GroupBy(p => new
			{
				p.EmployeeId,
				Stage = p.AttendanceDate == first ? p.EducationMediumStageId : null,
				Missing = p.StatusType == EmployeeAttendanceStatusType.Present && (p.TimeIn == null || p.TimeOut == null)
					? p.AttendanceDate : (DateOnly?)null
			})
			.Select(g => new
			{
				g.Key.EmployeeId, g.Key.Stage, g.Key.Missing,
				Present = g.Count(p => p.StatusType == EmployeeAttendanceStatusType.Present),
				HalfDay = g.Count(p => p.StatusType == EmployeeAttendanceStatusType.HalfDayLeave),
				Absent = g.Count(p => p.StatusType == EmployeeAttendanceStatusType.FullDayLeave)
			}));
		var incomplete = counts.Where(p => p.Missing.HasValue).ToList();
		var modes = incomplete.Count == 0 ? [] : await captureModes.ResolveForDatesAsync(
			incomplete.Select(p => p.EmployeeId), incomplete.Select(p => p.Missing!.Value));
		var summaries = new RegisterSummaries(employees, dates, calendar);
		foreach (var count in counts)
		{
			var totals = summaries.ByEmployee[count.EmployeeId];
			totals.Present += count.Present;
			totals.HalfDay += count.HalfDay;
			totals.Absent += count.Absent;
			if (count.Stage is { } stage)
				summaries.FirstStage[count.EmployeeId] = stage;
			if (count.Missing is { } day &&
				modes.GetValueOrDefault((count.EmployeeId, day), AttendanceCaptureMode.Integrated) != AttendanceCaptureMode.ManualStatus)
				totals.MissingPunch++;
		}
		return summaries;
	}
}

internal sealed class RegisterSummaries(Dictionary<Guid, EmployeeProjection> employees, List<DateOnly> dates,
	Dictionary<(Guid EmployeeId, DateOnly Date), RegisterCalendarDay> calendar)
{
	internal Dictionary<Guid, AttendanceRegisterSummaryDto> ByEmployee { get; } =
		employees.Keys.ToDictionary(id => id, _ => new AttendanceRegisterSummaryDto());
	internal Dictionary<Guid, Guid> FirstStage { get; } = [];

	internal IEnumerable<GroupedRegisterProjection> Groups(
		Dictionary<(Guid EmployeeId, string MonthYear), PayrollLockInfo> locks, HashSet<DateOnly> dayLocks)
	{
		// A locked payroll month covers all its dates. Count day locks once per
		// month, then add only holidays that have not already been locked.
		var months = dates.GroupBy(ToMonthYear)
			.Select(g => (g.Key, Days: g.Count(), DayLocks: g.Count(dayLocks.Contains))).ToArray();
		var holidays = calendar.Where(pair => pair.Value.Holiday != null)
			.ToLookup(pair => pair.Key.EmployeeId, pair => pair.Key.Date);
		foreach (var (id, employee) in employees)
		{
			var totals = ByEmployee[id];
			totals.Holiday = totals.Locked = 0;
			foreach (var (month, days, lockedDays) in months)
				totals.Locked += locks.GetValueOrDefault((id, month))?.IsLocked == true ? days : lockedDays;
			foreach (var date in holidays[id])
			{
				totals.Holiday++;
				if (!dayLocks.Contains(date) && locks.GetValueOrDefault((id, ToMonthYear(date)))?.IsLocked != true)
					totals.Locked++;
			}
			totals.Editable = dates.Count - totals.Locked;
			var first = new RegisterProjection
			{
				EmployeeId = id, EmployeeName = employee.EmployeeName, EmployeeCode = employee.EmployeeCode,
				Department = employee.Department, EmployeeGroup = employee.EmployeeGroup, RoleId = employee.RoleId,
				EducationMediumStageId = AttendanceRegisterRowProjectionBuilder.ResolveRegisterDisplayStage(
					FirstStage.TryGetValue(id, out var stage) ? stage : null, employee)
			};
			yield return BuildGroupedEmployee(first, totals, dates.Count, []);
		}
	}
}
