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
	public async Task<bool> IsHolidayAsync(WorkCalendarPolicy calendar, DateOnly date,
		CancellationToken cancellationToken = default)
	{
		var overrides = (await workCalendarHolidayRepository.GetQueryableAsync())
			.Where(x => x.AcademicYearId == calendar.AcademicYearId && x.WorkCalendarPolicyId == calendar.Id);
		var included = overrides.Where(x => x.IsIncluded && x.FromDate <= date && x.ToDate >= date)
			.Select(x => x.Id);
		if (calendar.HolidaySyncMode == WorkCalendarHolidaySyncMode.LinkedWithOverrides)
		{
			// A moved or excluded override still suppresses the original central dates.
			var linked = (await centralHolidayRepository.GetQueryableAsync())
				.Where(x => x.AcademicYearId == calendar.AcademicYearId && x.StartDate <= date && x.EndDate >= date &&
					!overrides.Any(row => row.CalendarHolidayId == x.Id));
			included = included.Concat(linked.Select(x => x.Id));
		}

		return await AsyncExecuter.AnyAsync(included, cancellationToken);
	}

	/// <summary>Every holiday row of these calendars, with the school's holidays added to the linked ones.</summary>
	public async Task<List<WorkCalendarHoliday>> GetRowsAsync(IReadOnlyCollection<WorkCalendarPolicy> selected,
		CancellationToken cancellationToken = default)
	{
		if (selected.Count == 0) return [];
		var ids = selected.Select(x => x.Id).ToArray();
		var rows = await AsyncExecuter.ToListAsync((await workCalendarHolidayRepository.GetQueryableAsync())
			.Where(x => ids.Contains(x.WorkCalendarPolicyId)), cancellationToken);
		var linked = selected.Where(x => x.HolidaySyncMode == WorkCalendarHolidaySyncMode.LinkedWithOverrides).ToList();
		if (linked.Count > 0)
		{
			var yearIds = linked.Select(x => x.AcademicYearId).Distinct().ToArray();
			var central = await AsyncExecuter.ToListAsync((await centralHolidayRepository.GetQueryableAsync())
				.Where(x => yearIds.Contains(x.AcademicYearId)), cancellationToken);
			// A moved or excluded override still suppresses the original central dates.
			var overridden = rows.Where(x => x.CalendarHolidayId.HasValue)
				.Select(x => (x.WorkCalendarPolicyId, x.CalendarHolidayId!.Value)).ToHashSet();
			rows.AddRange(linked.SelectMany(calendar => central
				.Where(x => x.AcademicYearId == calendar.AcademicYearId && !overridden.Contains((calendar.Id, x.Id)))
				.Select(x => FromCentral(calendar, x))));
		}
		return rows;
	}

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
		finalizedHolidays.AddRange(centralHolidays.Select(x => FromCentral(workCalendarPolicy, x)));

		return finalizedHolidays;
	}

	private WorkCalendarHoliday FromCentral(WorkCalendarPolicy calendar, Holiday holiday) => new(
		holiday.Id,
		CurrentTenant.Id,
		calendar.AcademicYearId,
		calendar.Id,
		holiday.StartDate,
		holiday.EndDate,
		holiday.HolidayName,
		WorkCalendarHolidaySource.CentralCalendar,
		holiday.Id,
		isIncluded: true,
		holiday.Description);
}
