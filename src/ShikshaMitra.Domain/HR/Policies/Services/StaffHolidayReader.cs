using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Employees;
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
public partial class StaffHolidayReader(
	IRepository<Holiday, Guid> schoolHolidays,
	IRepository<WorkCalendarHoliday, Guid> calendarHolidays,
	IRepository<Employee, Guid> employees) : DomainService
{
	// Ordinary days need neither policy graph. Keep each resolver local to this reader and its batch.
	private HrAttendanceWorkCalendarResolver AttendanceCalendars =>
		LazyServiceProvider.LazyGetRequiredService<HrAttendanceWorkCalendarResolver>();
	private HrPolicyResolver Policies => LazyServiceProvider.LazyGetRequiredService<HrPolicyResolver>();
	private WorkCalendarHolidayResolver Calendars => LazyServiceProvider.LazyGetRequiredService<WorkCalendarHolidayResolver>();

	public sealed record HolidayRange(DateOnly From, DateOnly To, string Name);

	internal sealed record CandidateRange(DateOnly From, DateOnly To, string Name, bool Published);
	public sealed record HolidayDates(IReadOnlyDictionary<DateOnly, string> Published, IReadOnlySet<DateOnly> Possible);

	public async Task<HolidayDates> ReadDatesAsync(DateOnly first, DateOnly last)
	{
		// A calendar override is only a candidate. Only published school holidays supply fallback names.
		var published = (await schoolHolidays.GetQueryableAsync())
			.Where(x => x.StartDate <= last && x.EndDate >= first)
			.Select(x => new { From = x.StartDate, To = x.EndDate, Name = x.HolidayName, Published = true });
		var included = (await calendarHolidays.GetQueryableAsync())
			.Where(x => x.IsIncluded && x.FromDate <= last && x.ToDate >= first)
			.Select(x => new { From = x.FromDate, To = x.ToDate, Name = string.Empty, Published = false }).Distinct();
		var ranges = await AsyncExecuter.ToListAsync(published.Concat(included)
			.Select(x => new CandidateRange(x.From, x.To, x.Name, x.Published)));
		var schoolNames = NamesByDate(ranges.Where(x => x.Published).OrderBy(x => x.From)
			.Select(x => new HolidayRange(x.From, x.To, x.Name)), first, last);
		var possible = NamesByDate(ranges.Where(x => !x.Published).Select(x => new HolidayRange(x.From, x.To, string.Empty)), first, last)
			.Keys.Concat(schoolNames.Keys).ToHashSet();
		return new(schoolNames, possible);
	}

	/// <summary>Whether any calendar in the school has a holiday on this date.</summary>
	public async Task<bool> AnyOnAsync(DateOnly date) =>
		await schoolHolidays.AnyAsync(x => x.StartDate <= date && x.EndDate >= date) ||
		await calendarHolidays.AnyAsync(x => x.IsIncluded && x.FromDate <= date && x.ToDate >= date);

	/// <summary>Finds holiday work on days that a later calendar change turned into working days. Reads nothing when no row has holiday work.</summary>
	public async Task MarkEndedHolidayWorkAsync(IEnumerable<EmployeeAttendance> attendance)
	{
		var worked = attendance.Where(row => row.HolidayWorkReason is not null).ToList();
		if (worked.Count == 0) return;
		var holidays = await ReadAsync(worked.Select(row => (row.EmployeeId, row.AttendanceDate)));
		foreach (var row in worked) row.HolidayWorkEnded = !holidays.ContainsKey((row.EmployeeId, row.AttendanceDate));
	}

	/// <summary>Returns the holiday name for each requested staff member and date on which they have a holiday.</summary>
	public Task<Dictionary<(Guid EmployeeId, DateOnly Date), string>> ReadAsync(
		IEnumerable<(Guid EmployeeId, DateOnly Date)> staffDays) => ReadCoreAsync(staffDays, null, null);

	// Register summaries and exports have already selected staff in the current school.
	// Reuse those same rows without loading a second, tracked copy through this repository.
	public Task<Dictionary<(Guid EmployeeId, DateOnly Date), string>> ReadBatchAsync(
		IReadOnlyCollection<IEmployeeGroupCandidate> staff, IReadOnlyCollection<DateOnly> dates,
		HrAttendanceWorkCalendarResolver? activeCalendars = null, HolidayDates? candidates = null) =>
		ReadCoreAsync(staff.SelectMany(person => dates.Select(day => (person.Id, day))), staff, activeCalendars, candidates);

	private async Task<Dictionary<(Guid EmployeeId, DateOnly Date), string>> ReadCoreAsync(
		IEnumerable<(Guid EmployeeId, DateOnly Date)> staffDays, IReadOnlyCollection<IEmployeeGroupCandidate>? staff,
		HrAttendanceWorkCalendarResolver? activeCalendars, HolidayDates? candidates = null)
	{
		var result = new Dictionary<(Guid EmployeeId, DateOnly Date), string>();
		var days = staffDays.ToHashSet();
		if (days.Count == 0) return result;

		var first = days.Min(day => day.Date);
		var last = days.Max(day => day.Date);
		candidates ??= await ReadDatesAsync(first, last);
		var schoolNames = candidates.Published;
		var possible = candidates.Possible;
		days.RemoveWhere(day => !possible.Contains(day.Date));
		if (days.Count == 0) return result;

		if (staff == null)
		{
			var ids = days.Select(day => day.EmployeeId).Distinct().ToArray();
			staff = await AsyncExecuter.ToListAsync((await employees.GetQueryableAsync()).Where(x => Enumerable.Contains(ids, x.Id)));
		}
		// The register owns its open batch for the full requested date range. Other callers open their own.
		var attendanceCalendars = activeCalendars ?? AttendanceCalendars;
		using var attendanceReads = activeCalendars == null ? await attendanceCalendars.BeginReadBatchAsync(staff, first, last) : null;
		using var policyReads = activeCalendars == null
			? Policies.BeginReadBatch(staff, restrictAssignmentsToPage: true)
			: Policies.BeginHolidayReadBatch();
		var register = activeCalendars == null ? null : new RegisterHolidays(activeCalendars, Calendars);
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
				{
					var rows = await (register?.RowsAsync(calendar) ?? Calendars.GetAsync(calendar.AcademicYearId, calendar));
					names = NamesByDate(rows.Where(x => x.IsIncluded).OrderBy(x => x.FromDate).ThenBy(x => x.HolidayName)
						.Select(x => new HolidayRange(x.FromDate, x.ToDate, x.HolidayName)), first, last);
					attendanceNames.Add(calendar.Id, names);
				}
				var name = names.GetValueOrDefault(date);
				if (name is null && !PayrollMonthCalendar.IsWeeklyOff(date.DayOfWeek, calendar.WeeklyOffPattern, calendar.GetCustomWeeklyOffs()))
					continue;

				if (payrollMonth != (date.Year, date.Month))
				{
					payrollMonth = (date.Year, date.Month);
					payroll = await ReadPayrollMonthAsync(person.Key, date.Year, date.Month, payrollMonths, register);
				}
				if (payroll?.IsWorkingDay(date) == true) continue;
				name ??= payroll?.HolidayNames.GetValueOrDefault(date);
				if (name is not null) result.Add((person.Key, date), name);
			}
		}

		return result;
	}

	public static Dictionary<DateOnly, string> NamesByDate(IEnumerable<HolidayRange> ranges, DateOnly first, DateOnly last)
	{
		var names = new Dictionary<DateOnly, string>();
		foreach (var range in ranges)
			for (var day = Math.Max(first.DayNumber, range.From.DayNumber); day <= Math.Min(last.DayNumber, range.To.DayNumber); day++)
				names.TryAdd(DateOnly.FromDayNumber(day), range.Name);
		return names;
	}
}
