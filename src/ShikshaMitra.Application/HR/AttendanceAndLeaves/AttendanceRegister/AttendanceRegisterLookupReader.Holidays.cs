using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterLookupReader
{
	internal Task<Dictionary<(Guid EmployeeId, DateOnly Date), string>> BuildStaffHolidayLookupAsync(
		IEnumerable<(Guid EmployeeId, DateOnly Date)> staffDays) => staffHolidays.ReadAsync(staffDays);

	internal async Task<Dictionary<DateOnly, HolidayInfo>> BuildHolidayLookupAsync(IEnumerable<DateOnly> dates)
	{
		var dateList = dates.Distinct().OrderBy(x => x).ToList();
		if (dateList.Count == 0)
		{
			return new Dictionary<DateOnly, HolidayInfo>();
		}

		var start = dateList.First();
		var end = dateList.Last();
		var query = await holidayRepository.GetQueryableAsync();
		var holidays = await asyncExecuter.ToListAsync(query
			.Where(x => x.StartDate <= end && x.EndDate >= start));
		var lookup = new Dictionary<DateOnly, HolidayInfo>();
		var requestedDates = dateList.ToHashSet();

		foreach (var holiday in holidays.OrderBy(x => x.StartDate))
		{
			var first = Math.Max(start.DayNumber, holiday.StartDate.DayNumber);
			var last = Math.Min(end.DayNumber, holiday.EndDate.DayNumber);
			for (var day = first; day <= last; day++)
			{
				var date = DateOnly.FromDayNumber(day);
				if (requestedDates.Contains(date))
					lookup.TryAdd(date, new HolidayInfo(holiday.HolidayName));
			}
		}

		return lookup;
	}

	// Reuse policy assignments and holiday intervals while building bounded windows of staff-days.
	internal sealed class ReportCalendar(IDisposable batch, Dictionary<(Guid EmployeeId, DateOnly Date), string> holidays) : IDisposable
	{
		internal Dictionary<Guid, IReadOnlyList<int>> WeeklyOffs { get; } = [];
		internal Dictionary<(Guid EmployeeId, DateOnly Date), string> Holidays { get; } = holidays;
		public void Dispose() => batch.Dispose();
	}

	internal async Task<ReportCalendar> OpenReportCalendarAsync(Guid[] ids, DateOnly start, DateOnly end)
	{
		using var tracking = employeeRepository.DisableTracking();
		var staff = await asyncExecuter.ToListAsync((await employeeRepository.GetQueryableAsync())
			.Where(x => Enumerable.Contains(ids, x.Id)));
		var dates = Enumerable.Range(start.DayNumber, end.DayNumber - start.DayNumber + 1).Select(DateOnly.FromDayNumber).ToList();
		var holidays = await staffHolidays.ReadAsync(StaffDays(ids, dates));
		return new(await attendanceWorkCalendarResolver.BeginReadBatchAsync(staff, start, end), holidays);
	}

	private static IEnumerable<(Guid EmployeeId, DateOnly Date)> StaffDays(IReadOnlyCollection<Guid> ids, IReadOnlyCollection<DateOnly> dates) =>
		ids.SelectMany(id => dates.Select(date => (id, date)));

	internal async Task<Dictionary<(Guid EmployeeId, DateOnly Date), RegisterCalendarDay>> BuildEmployeeCalendarLookupAsync(
		IEnumerable<Guid> employeeIds,
		IEnumerable<DateOnly> dates,
		bool includeWeeklyOffs = false, bool holidaysOnly = false, ReportCalendar? report = null)
	{
		var distinctEmployeeIds = employeeIds.Distinct().ToList();
		var dateList = dates.Distinct().OrderBy(x => x).ToList();
		if (distinctEmployeeIds.Count == 0 || dateList.Count == 0)
		{
			return new Dictionary<(Guid EmployeeId, DateOnly Date), RegisterCalendarDay>();
		}

		var result = new Dictionary<(Guid EmployeeId, DateOnly Date), RegisterCalendarDay>();
		var start = dateList.First();
		var end = dateList.Last();
		// When weekly offs are requested an unresolved policy is an error, so there is no fallback.
		var centralHolidayLookup = includeWeeklyOffs ? new Dictionary<DateOnly, HolidayInfo>() : await BuildHolidayLookupAsync(dateList);
		var query = await workCalendarHolidayRepository.GetQueryableAsync();
		if (holidaysOnly && !includeWeeklyOffs)
		{
			// Summary rows only need the calendar on dates that can produce a holiday.
			var intervals = await asyncExecuter.ToListAsync(query
				.Where(holiday => holiday.IsIncluded && holiday.ToDate >= start && holiday.FromDate <= end)
				.Select(holiday => new { holiday.FromDate, holiday.ToDate }).Distinct());
			var possibleHolidays = centralHolidayLookup.Keys.ToHashSet();
			foreach (var interval in intervals)
			{
				var first = Math.Max(start.DayNumber, interval.FromDate.DayNumber);
				var last = Math.Min(end.DayNumber, interval.ToDate.DayNumber);
				for (var day = first; day <= last; day++)
					possibleHolidays.Add(DateOnly.FromDayNumber(day));
			}
			dateList.RemoveAll(date => !possibleHolidays.Contains(date));
			if (dateList.Count == 0) return result;
		}
		// A summary only reads staff to resolve policies. Tracking the entire school
		// adds repeated change detection to the remaining register queries.
		using var tracking = holidaysOnly ? employeeRepository.DisableTracking() : null;
		using var batch = report == null
			? await attendanceWorkCalendarResolver.BeginReadBatchAsync(
				await asyncExecuter.ToListAsync((await employeeRepository.GetQueryableAsync()).Where(x => distinctEmployeeIds.Contains(x.Id))),
				start, end)
			: null;
		var weeklyOffsByCalendar = report?.WeeklyOffs ?? [];
		var holidays = report?.Holidays ?? await staffHolidays.ReadAsync(StaffDays(distinctEmployeeIds, dateList));

		foreach (var employeeId in distinctEmployeeIds)
		{
			(DateOnly Date, AttendancePolicy Policy, WorkCalendarPolicy Calendar)? previous = null;
			foreach (var date in dateList)
			{
				(AttendancePolicy Policy, WorkCalendarPolicy Calendar) resolved;
				try
				{
					if (previous is { } prior && attendanceWorkCalendarResolver.CanReuseAttendanceCalendar(employeeId, prior.Date, date))
						resolved = (prior.Policy, prior.Calendar);
					else
					{
						resolved = await attendanceWorkCalendarResolver.ResolveAttendanceAsync(employeeId, date.ToDateTime(TimeOnly.MinValue));
						previous = (date, resolved.Policy, resolved.Calendar);
					}
				}
				catch (Exception exception) when (exception is BusinessException or Volo.Abp.Domain.Entities.EntityNotFoundException)
				{
					if (includeWeeklyOffs) throw;
					previous = null;
					var issue = exception switch
					{
						BusinessException error when error.Code is HRErrorCodes.HrPolicyInvalidWorkCalendar or HRErrorCodes.WorkCalendarPolicyMustBeActive => "calendarUnavailable",
						Volo.Abp.Domain.Entities.EntityNotFoundException error when error.EntityType == typeof(WorkCalendarPolicy) => "calendarUnavailable",
						_ => "attendancePolicyUnavailable"
					};
					result.Add((employeeId, date), new(centralHolidayLookup.GetValueOrDefault(date), null, false, issue));
					continue;
				}

				var calendarId = resolved.Calendar.Id;
				if (!weeklyOffsByCalendar.TryGetValue(calendarId, out var customWeeklyOffs))
				{
					customWeeklyOffs = resolved.Calendar.GetCustomWeeklyOffs();
					weeklyOffsByCalendar.Add(calendarId, customWeeklyOffs);
				}
				var weeklyOff = ShikshaMitra.HR.Payroll.Services.PayrollMonthCalendar.IsWeeklyOff(
					date.DayOfWeek, resolved.Calendar.WeeklyOffPattern, customWeeklyOffs);
				var dayHoliday = includeWeeklyOffs && weeklyOff ? new HolidayInfo("Weekly off")
					: holidays.TryGetValue((employeeId, date), out var holidayName) ? new HolidayInfo(holidayName) : null;
				result.Add((employeeId, date), new(dayHoliday, resolved.Policy, weeklyOff, null));
			}
		}

		return result;
	}
}
