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

	internal async Task<Dictionary<(Guid EmployeeId, DateOnly Date), HolidayInfo>> BuildEmployeeHolidayLookupAsync(
		IEnumerable<Guid> employeeIds,
		IEnumerable<DateOnly> dates,
		bool includeWeeklyOffs = false)
	{
		var distinctEmployeeIds = employeeIds.Distinct().ToList();
		var dateList = dates.Distinct().OrderBy(x => x).ToList();
		if (distinctEmployeeIds.Count == 0 || dateList.Count == 0)
		{
			return new Dictionary<(Guid EmployeeId, DateOnly Date), HolidayInfo>();
		}

		var result = new Dictionary<(Guid EmployeeId, DateOnly Date), HolidayInfo>();
		var start = dateList.First();
		var end = dateList.Last();
		var centralHolidayLookup = await BuildHolidayLookupAsync(dateList);
		var query = await workCalendarHolidayRepository.GetQueryableAsync();
		var staff = await asyncExecuter.ToListAsync((await employeeRepository.GetQueryableAsync()).Where(x => distinctEmployeeIds.Contains(x.Id)));
		using var batch = await attendanceWorkCalendarResolver.BeginReadBatchAsync(staff, start, end);
		var holidaysByCalendar = new Dictionary<Guid, Dictionary<DateOnly, HolidayInfo>>();

		foreach (var employeeId in distinctEmployeeIds)
		{
			foreach (var date in dateList)
			{
				WorkCalendarPolicy workCalendar;
				try
				{
					workCalendar = await attendanceWorkCalendarResolver.ResolveAsync(employeeId, date.ToDateTime(TimeOnly.MinValue));
				}
				catch (Exception exception) when (exception is BusinessException or Volo.Abp.Domain.Entities.EntityNotFoundException)
				{
					if (includeWeeklyOffs) throw;
					if (centralHolidayLookup.TryGetValue(date, out var fallbackHoliday))
					{
						result.TryAdd((employeeId, date), fallbackHoliday);
					}
					continue;
				}

				var calendarId = workCalendar.Id;
				if (includeWeeklyOffs && ShikshaMitra.HR.Payroll.Services.PayrollMonthCalendar.IsWeeklyOff(date.DayOfWeek, workCalendar.WeeklyOffPattern, workCalendar.GetCustomWeeklyOffs()))
				{
					result.TryAdd((employeeId, date), new HolidayInfo("Weekly off"));
				}
				if (!holidaysByCalendar.TryGetValue(calendarId, out var holidays))
				{
					var calendarHolidays = await asyncExecuter.ToListAsync(query.Where(x =>
						x.WorkCalendarPolicyId == calendarId &&
						x.IsIncluded &&
						x.ToDate >= start &&
						x.FromDate <= end));
					holidays = new Dictionary<DateOnly, HolidayInfo>();
					foreach (var holiday in calendarHolidays.OrderBy(x => x.FromDate).ThenBy(x => x.HolidayName))
					{
						var first = Math.Max(start.DayNumber, holiday.FromDate.DayNumber);
						var last = Math.Min(end.DayNumber, holiday.ToDate.DayNumber);
						var info = new HolidayInfo(holiday.HolidayName);
						for (var day = first; day <= last; day++)
							holidays.TryAdd(DateOnly.FromDayNumber(day), info);
					}
					holidaysByCalendar[calendarId] = holidays;
				}
				if (holidays.TryGetValue(date, out var calendarHoliday))
					result.TryAdd((employeeId, date), calendarHoliday);
			}
		}

		return result;
	}
}
