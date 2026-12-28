using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Employees;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterLookupReader
{
	internal Task<Dictionary<(Guid EmployeeId, DateOnly Date), string>> BuildStaffHolidayLookupAsync(
		IEnumerable<(Guid EmployeeId, DateOnly Date)> staffDays) => staffHolidays.ReadAsync(staffDays);

	private sealed record CalendarStaff(Guid Id, Guid RoleId, string? Department, EmployeeGroupType? EmployeeGroup,
		string? FirstName, string? LastName, GenderType? GenderType) : IEmployeeGroupCandidate
	{
		public string EmployeeName => string.Join(" ", new[] { FirstName, LastName }.Where(x => !string.IsNullOrWhiteSpace(x)));
	}

	private async Task<List<CalendarStaff>> ReadCalendarStaffAsync(Guid[] ids)
	{
		var query = await employeeRepository.GetQueryableAsync();
		return await asyncExecuter.ToListAsync(query.Where(x => Enumerable.Contains(ids, x.Id))
			.Select(x => new CalendarStaff(x.Id, x.RoleId, x.Department, x.EmployeeGroup, x.FirstName, x.LastName, x.GenderType)));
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
		var staff = await ReadCalendarStaffAsync(ids);
		var dates = Enumerable.Range(start.DayNumber, end.DayNumber - start.DayNumber + 1).Select(DateOnly.FromDayNumber).ToList();
		var holidays = await staffHolidays.ReadBatchAsync(staff, dates);
		return new(await Calendars.BeginReadBatchAsync(staff, start, end), holidays);
	}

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
		// A preloaded report can skip this read only when a missing policy must throw.
		var candidates = report == null || !includeWeeklyOffs ? await staffHolidays.ReadDatesAsync(start, end) : null;
		if (holidaysOnly && !includeWeeklyOffs && candidates != null)
		{
			dateList.RemoveAll(date => !candidates.Possible.Contains(date));
			if (dateList.Count == 0) return result;
		}

		var calendars = Calendars;
		var staff = report == null ? await ReadCalendarStaffAsync([.. distinctEmployeeIds]) : null;
		// A holiday in a partial month still depends on the assignment in effect on its last day.
		var monthEnd = new DateOnly(end.Year, end.Month, DateTime.DaysInMonth(end.Year, end.Month));
		using var batch = staff == null ? null : await calendars.BeginReadBatchAsync(staff, start, monthEnd);
		var weeklyOffsByCalendar = report?.WeeklyOffs ?? [];
		var holidays = report?.Holidays ?? await staffHolidays.ReadBatchAsync(staff!, dateList, calendars, candidates);

		foreach (var employeeId in distinctEmployeeIds)
		{
			(DateOnly Date, AttendancePolicy Policy, WorkCalendarPolicy Calendar)? previous = null;
			foreach (var date in dateList)
			{
				(AttendancePolicy Policy, WorkCalendarPolicy Calendar) resolved;
				try
				{
					if (previous is { } prior && calendars.CanReuseAttendanceCalendar(employeeId, prior.Date, date))
						resolved = (prior.Policy, prior.Calendar);
					else
					{
						resolved = await calendars.ResolveAttendanceAsync(employeeId, date.ToDateTime(TimeOnly.MinValue));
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
					var fallback = candidates!.Published.TryGetValue(date, out var name) ? new HolidayInfo(name) : null;
					result.Add((employeeId, date), new(fallback, null, false, issue));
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
