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
	// Summaries only test for a holiday. Timing and weekly-off details use the full resolver.
	private static Dictionary<(Guid, DateOnly), RegisterCalendarDay> SharedHolidays(
		Guid[] employees, AttendanceSummaryCalendar calendar)
	{
		var days = new Dictionary<(Guid, DateOnly), RegisterCalendarDay>();
		foreach (var (date, name) in calendar.Holidays)
		{
			var holiday = new RegisterCalendarDay(new HolidayInfo(name), null, false, null);
			foreach (var id in employees) days.Add((id, date), holiday);
		}
		return days;
	}

	private async Task<Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceCaptureMode>> ResolveSummaryModesAsync(
		List<EmployeeProjection> roster, RegisterSummaries? summaries, IReadOnlyCollection<RegisterPunch> daily, AttendanceCaptureMode? sharedMode)
	{
		if (summaries?.IncompletePunches.Count is null or 0 && !daily.Any(IsIncomplete)) return [];
		var incomplete = daily.Where(IsIncomplete).Select(p => (p.EmployeeId, p.AttendanceDate))
			.Concat(summaries?.IncompletePunches ?? []);
		var modes = sharedMode is { } mode
			? incomplete.Distinct().ToDictionary(pair => pair, _ => mode)
			: await captureModes.Value.ResolveIncompleteAsync(roster, incomplete);
		if (summaries != null)
		{
			foreach (var key in summaries.IncompletePunches)
			{
				if (modes.GetValueOrDefault(key, AttendanceCaptureMode.Integrated) != AttendanceCaptureMode.ManualStatus)
					summaries.ByEmployee[key.EmployeeId].MissingPunch++;
			}
		}
		return modes;
	}

	internal sealed record MarkCounts(Guid EmployeeId, Guid? Stage, DateOnly? Missing, int Present, int HalfDay,
		int Absent, int MissingPunch);

	internal static IQueryable<MarkCounts> Counts(IQueryable<EmployeeAttendance> query, Guid[] ids,
		DateOnly first, AttendanceCaptureMode? sharedMode)
	{
		var resolveByDate = !sharedMode.HasValue;
		var countMissing = sharedMode.HasValue && sharedMode != AttendanceCaptureMode.ManualStatus;
		// The unique tenant/employee/day key gives one status per marked day. Keep only
		// the first day's display stage and the dates that need a capture policy lookup.
		return query.Where(p => Enumerable.Contains(ids, p.EmployeeId))
			.GroupBy(p => new
			{
				p.EmployeeId,
				Stage = p.AttendanceDate == first ? p.EducationMediumStageId : null,
				Missing = resolveByDate && p.StatusType == EmployeeAttendanceStatusType.Present && (p.TimeIn == null || p.TimeOut == null)
					? p.AttendanceDate : (DateOnly?)null
			})
			.Select(g => new MarkCounts(
				g.Key.EmployeeId, g.Key.Stage, g.Key.Missing,
				g.Count(p => p.StatusType == EmployeeAttendanceStatusType.Present),
				g.Count(p => p.StatusType == EmployeeAttendanceStatusType.HalfDayLeave),
				g.Count(p => p.StatusType == EmployeeAttendanceStatusType.FullDayLeave),
				countMissing ? g.Count(p => p.StatusType == EmployeeAttendanceStatusType.Present &&
					(p.TimeIn == null || p.TimeOut == null)) : 0));
	}

	private async Task<RegisterSummaries> LoadSummariesAsync(IQueryable<EmployeeAttendance> query,
		Dictionary<Guid, EmployeeProjection> employees, List<DateOnly> dates,
		Dictionary<(Guid, DateOnly), RegisterCalendarDay> calendar, AttendanceCaptureMode? sharedMode,
		IReadOnlyDictionary<DateOnly, string>? sharedHolidays)
	{
		var counts = await asyncExecuter.ToListAsync(Counts(query, employees.Keys.ToArray(), dates[0], sharedMode));
		var summaries = new RegisterSummaries(employees, dates, calendar, sharedHolidays);
		foreach (var count in counts)
		{
			var totals = summaries.ByEmployee[count.EmployeeId];
			totals.Present += count.Present;
			totals.HalfDay += count.HalfDay;
			totals.Absent += count.Absent;
			totals.MissingPunch += count.MissingPunch;
			if (count.Stage is { } stage)
				summaries.FirstStage[count.EmployeeId] = stage;
			if (count.Missing is { } day)
				summaries.IncompletePunches.Add((count.EmployeeId, day));
		}
		return summaries;
	}
}

internal sealed class RegisterSummaries(Dictionary<Guid, EmployeeProjection> employees, List<DateOnly> dates,
	Dictionary<(Guid EmployeeId, DateOnly Date), RegisterCalendarDay> calendar,
	IReadOnlyDictionary<DateOnly, string>? sharedHolidays = null)
{
	internal Dictionary<Guid, AttendanceRegisterSummaryDto> ByEmployee { get; } =
		employees.Keys.ToDictionary(id => id, _ => new AttendanceRegisterSummaryDto());
	internal Dictionary<Guid, Guid> FirstStage { get; } = [];
	internal List<(Guid EmployeeId, DateOnly Date)> IncompletePunches { get; } = [];

	internal IEnumerable<GroupedRegisterProjection> Groups(
		Dictionary<(Guid EmployeeId, string MonthYear), PayrollLockInfo> locks, HashSet<DateOnly> dayLocks)
	{
		// Count shared holidays and day locks once per month, including overlaps.
		// A locked payroll month still overrides every individual day in that month.
		var months = dates.GroupBy(ToMonthYear)
			.Select(g => (g.Key, Days: g.Count(), Locked: g.Count(date =>
				dayLocks.Contains(date) || sharedHolidays?.ContainsKey(date) == true))).ToArray();
		var holidays = sharedHolidays == null
			? calendar.Where(pair => pair.Value.Holiday != null)
				.ToLookup(pair => pair.Key.EmployeeId, pair => pair.Key.Date)
			: null;
		foreach (var (id, employee) in employees)
		{
			var totals = ByEmployee[id];
			totals.Holiday = sharedHolidays?.Count ?? 0;
			totals.Locked = 0;
			foreach (var (month, days, lockedDays) in months)
				totals.Locked += locks.GetValueOrDefault((id, month))?.IsLocked == true ? days : lockedDays;
			foreach (var date in holidays?[id] ?? [])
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
