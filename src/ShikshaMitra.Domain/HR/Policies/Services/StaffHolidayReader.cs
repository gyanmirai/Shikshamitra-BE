using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Services;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.Policies;

/// <summary>
/// Finds the days that are a holiday for a particular person. A day stays a working day for them
/// when either their attendance calendar or their payroll calendar schedules it, because payroll
/// cannot be locked while a scheduled day has no mark.
/// </summary>
public class StaffHolidayReader(
	IRepository<Holiday, Guid> schoolHolidays,
	IRepository<WorkCalendarHoliday, Guid> calendarHolidays,
	IRepository<Employee, Guid> employees,
	HrAttendanceWorkCalendarResolver attendanceCalendars,
	HrPolicyResolver policies,
	WorkCalendarHolidayResolver calendars) : DomainService
{
	private sealed record HolidayRange(DateOnly From, DateOnly To, string Name);

	/// <summary>Whether any calendar in the school has a holiday on this date.</summary>
	public async Task<bool> AnyOnAsync(DateOnly date) =>
		await schoolHolidays.AnyAsync(x => x.StartDate <= date && x.EndDate >= date) ||
		await calendarHolidays.AnyAsync(x => x.IsIncluded && x.FromDate <= date && x.ToDate >= date);

	/// <summary>Whether payroll expects this person at work, even if their attendance calendar has the day off.</summary>
	public async Task<bool> IsPayrollWorkingDayAsync(Guid employeeId, DateOnly date) =>
		(await ReadPayrollMonthAsync(employeeId, date.Year, date.Month, []))?.WorkingUnits.GetValueOrDefault(date) > 0m;

	/// <summary>Finds holiday work on days that a later calendar change turned into working days. Reads nothing when no row has holiday work.</summary>
	public async Task MarkEndedHolidayWorkAsync(IEnumerable<EmployeeAttendance> attendance)
	{
		var worked = attendance.Where(row => row.HolidayWorkReason is not null).ToList();
		if (worked.Count == 0) return;
		var holidays = await ReadAsync(worked.Select(row => (row.EmployeeId, row.AttendanceDate)));
		foreach (var row in worked) row.HolidayWorkEnded = !holidays.ContainsKey((row.EmployeeId, row.AttendanceDate));
	}

	/// <returns>The holiday name for each person and date that is a holiday for that person.</returns>
	public async Task<Dictionary<(Guid EmployeeId, DateOnly Date), string>> ReadAsync(
		IEnumerable<(Guid EmployeeId, DateOnly Date)> staffDays)
	{
		var result = new Dictionary<(Guid EmployeeId, DateOnly Date), string>();
		var days = staffDays.ToHashSet();
		if (days.Count == 0) return result;

		var first = days.Min(day => day.Date);
		var last = days.Max(day => day.Date);
		var schoolRanges = await AsyncExecuter.ToListAsync((await schoolHolidays.GetQueryableAsync())
			.Where(x => x.StartDate <= last && x.EndDate >= first).OrderBy(x => x.StartDate)
			.Select(x => new HolidayRange(x.StartDate, x.EndDate, x.HolidayName)));
		var calendarRanges = await AsyncExecuter.ToListAsync((await calendarHolidays.GetQueryableAsync())
			.Where(x => x.IsIncluded && x.FromDate <= last && x.ToDate >= first)
			.Select(x => new { x.FromDate, x.ToDate }).Distinct());
		var schoolNames = NamesByDate(schoolRanges, first, last);
		var possible = NamesByDate(calendarRanges.Select(x => new HolidayRange(x.FromDate, x.ToDate, string.Empty)), first, last)
			.Keys.Concat(schoolNames.Keys).ToHashSet();
		days.RemoveWhere(day => !possible.Contains(day.Date));
		if (days.Count == 0) return result;

		var ids = days.Select(day => day.EmployeeId).Distinct().ToArray();
		var staff = await AsyncExecuter.ToListAsync((await employees.GetQueryableAsync()).Where(x => Enumerable.Contains(ids, x.Id)));
		using var attendanceReads = await attendanceCalendars.BeginReadBatchAsync(staff, first, last);
		using var policyReads = policies.BeginReadBatch(staff, restrictAssignmentsToPage: true);
		var attendanceNames = new Dictionary<Guid, Dictionary<DateOnly, string>>();
		var payrollMonths = new Dictionary<(Guid Calendar, Guid Policy, int Year, int Month), PayrollMonth>();
		foreach (var person in days.GroupBy(day => day.EmployeeId))
		{
			(DateOnly Date, WorkCalendarPolicy Calendar)? previous = null;
			PayrollMonth? payroll = null;
			var payrollMonth = (Year: 0, Month: 0);
			foreach (var date in person.Select(day => day.Date).Order())
			{
				WorkCalendarPolicy calendar;
				try
				{
					calendar = previous is { } prior && attendanceCalendars.CanReuseAttendanceCalendar(person.Key, prior.Date, date)
						? prior.Calendar
						: await attendanceCalendars.ResolveAsync(person.Key, date.ToDateTime(TimeOnly.MinValue));
				}
				catch (Exception exception) when (exception is BusinessException or EntityNotFoundException)
				{
					// Without a usable calendar, the published school holidays are the only schedule left.
					previous = null;
					if (schoolNames.TryGetValue(date, out var schoolHoliday)) result.Add((person.Key, date), schoolHoliday);
					continue;
				}
				previous = (date, calendar);
				if (!attendanceNames.TryGetValue(calendar.Id, out var names))
					attendanceNames.Add(calendar.Id, names = NamesByDate((await calendars.GetAsync(calendar.AcademicYearId, calendar))
						.Where(x => x.IsIncluded).OrderBy(x => x.FromDate).ThenBy(x => x.HolidayName)
						.Select(x => new HolidayRange(x.FromDate, x.ToDate, x.HolidayName)), first, last));
				var name = names.GetValueOrDefault(date);
				if (name is null && !PayrollMonthCalendar.IsWeeklyOff(date.DayOfWeek, calendar.WeeklyOffPattern, calendar.GetCustomWeeklyOffs()))
					continue;

				if (payrollMonth != (date.Year, date.Month))
				{
					payrollMonth = (date.Year, date.Month);
					payroll = await ReadPayrollMonthAsync(person.Key, date.Year, date.Month, payrollMonths);
				}
				if (payroll?.WorkingUnits.GetValueOrDefault(date) > 0m) continue;
				name ??= payroll?.HolidayNames.GetValueOrDefault(date);
				if (name is not null) result.Add((person.Key, date), name);
			}
		}

		return result;
	}

	private sealed record PayrollMonth(Dictionary<DateOnly, decimal> WorkingUnits, Dictionary<DateOnly, string> HolidayNames);

	private async Task<PayrollMonth?> ReadPayrollMonthAsync(Guid employeeId, int year, int month,
		Dictionary<(Guid Calendar, Guid Policy, int Year, int Month), PayrollMonth> cache)
	{
		HrResolvedPolicies resolved;
		try
		{
			resolved = await policies.ResolveAsync(employeeId, PayrollRunRules.GetPayrollPolicyResolutionDate(year, month));
		}
		catch (Exception exception) when (exception is BusinessException or EntityNotFoundException)
		{
			return null;
		}

		var calendar = resolved.PayrollWorkCalendarPolicy;
		var key = (calendar.Id, resolved.PayrollPolicy.Id, year, month);
		if (cache.TryGetValue(key, out var cached)) return cached;
		var included = await calendars.GetIncludedAsync(calendar.Id, year, month);
		var overrides = resolved.PayrollPolicy.GetHolidayOverrides();
		var units = PayrollMonthCalendar.BuildWorkingUnitsByDate(year, month, included,
			resolved.PayrollPolicy.SaturdayWorkPolicy, overrides, calendar);
		var names = PayrollMonthCalendar.GetResolvedHolidayDaysInMonth(year, month, included, overrides)
			.GroupBy(day => day.Date).ToDictionary(group => group.Key, group => group.First().HolidayName);
		return cache[key] = new(units, names);
	}

	private static Dictionary<DateOnly, string> NamesByDate(IEnumerable<HolidayRange> ranges, DateOnly first, DateOnly last)
	{
		var names = new Dictionary<DateOnly, string>();
		foreach (var range in ranges)
			for (var day = Math.Max(first.DayNumber, range.From.DayNumber); day <= Math.Min(last.DayNumber, range.To.DayNumber); day++)
				names.TryAdd(DateOnly.FromDayNumber(day), range.Name);
		return names;
	}
}
