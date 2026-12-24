using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Calendar.Holidays;
using System.Threading;
using Volo.Abp.Domain.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Policies;

public class WorkCalendarHolidayResolver(
	IRepository<WorkCalendarPolicy, Guid> calendars,
	IRepository<WorkCalendarHoliday, Guid> workCalendarHolidayRepository,
	IRepository<Holiday, Guid> centralHolidayRepository)
	: DomainService
{
	public async Task<List<Holiday>> GetIncludedAsync(Guid calendarId, int year, int month,
		CancellationToken cancellationToken = default)
	{
		var calendar = await calendars.GetAsync(calendarId, includeDetails: false, cancellationToken: cancellationToken);
		var first = new DateOnly(year, month, 1);
		var last = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
		var rows = await GetAsync(calendar.AcademicYearId, calendar, cancellationToken);
		return rows.Where(x => x.IsIncluded && x.ToDate >= first && x.FromDate <= last)
			.OrderBy(x => x.FromDate)
			.ThenBy(x => x.HolidayName)
			.ThenBy(x => x.Id)
			.Select(x => x.ToCalendarHoliday(CurrentTenant.Id))
			.ToList();
	}

	public async Task<List<WorkCalendarHoliday>> GetAsync(Guid academicYearId, WorkCalendarPolicy workCalendarPolicy,
		CancellationToken cancellationToken = default)
	{
		var workCalendarHolidayQuery = await workCalendarHolidayRepository.GetQueryableAsync();
		var finalizedHolidays = await AsyncExecuter.ToListAsync(workCalendarHolidayQuery
			.Where(x =>
				x.AcademicYearId == academicYearId &&
				x.WorkCalendarPolicyId == workCalendarPolicy.Id), cancellationToken);

		if (workCalendarPolicy.HolidaySyncMode != WorkCalendarHolidaySyncMode.LinkedWithOverrides)
		{
			return finalizedHolidays;
		}

		var existingCalendarHolidayIds = finalizedHolidays
			.Where(x => x.CalendarHolidayId.HasValue)
			.Select(x => x.CalendarHolidayId!.Value)
			.ToHashSet();
		var centralHolidayQuery = await centralHolidayRepository.GetQueryableAsync();
		var centralHolidays = await AsyncExecuter.ToListAsync(centralHolidayQuery
			.Where(x => x.AcademicYearId == academicYearId && !existingCalendarHolidayIds.Contains(x.Id)), cancellationToken);
		finalizedHolidays.AddRange(centralHolidays.Select(x => new WorkCalendarHoliday(
			x.Id,
			CurrentTenant.Id,
			academicYearId,
			workCalendarPolicy.Id,
			x.StartDate,
			x.EndDate,
			x.HolidayName,
			WorkCalendarHolidaySource.CentralCalendar,
			x.Id,
			isIncluded: true,
			x.Description)));

		return finalizedHolidays;
	}
}
