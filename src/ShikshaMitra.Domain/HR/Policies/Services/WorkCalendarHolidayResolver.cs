using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Payroll.Services;
using System.Threading;
using Volo.Abp.Domain.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Policies;

public class WorkCalendarHolidayResolver(
	Lazy<IRepository<WorkCalendarPolicy, Guid>> calendars,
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

	/// <summary>
	/// Reads the selected calendars with the holidays that fall in the period, in one query.
	/// A calendar without a holiday in the period is still returned.
	/// </summary>
	public async Task<Dictionary<Guid, WorkCalendarPeriod>> GetPeriodsAsync(IQueryable<WorkCalendarPolicy> selected,
		DateOnly first, DateOnly last, CancellationToken cancellationToken = default)
	{
		var overrides = await workCalendarHolidayRepository.GetQueryableAsync();
		var centralHolidays = await centralHolidayRepository.GetQueryableAsync();
		var included =
			from calendar in selected
			join row in overrides on new { calendar.Id, calendar.AcademicYearId } equals new { Id = row.WorkCalendarPolicyId, row.AcademicYearId }
			where row.IsIncluded && row.FromDate <= last && row.ToDate >= first
			select new { calendar.Id, From = (DateOnly?) row.FromDate, To = (DateOnly?) row.ToDate };
		// A moved or excluded override still suppresses the original central dates.
		var linked =
			from calendar in selected.Where(x => x.HolidaySyncMode == WorkCalendarHolidaySyncMode.LinkedWithOverrides)
			join holiday in centralHolidays on calendar.AcademicYearId equals holiday.AcademicYearId
			where holiday.StartDate <= last && holiday.EndDate >= first && !overrides.Any(row =>
				row.AcademicYearId == calendar.AcademicYearId && row.WorkCalendarPolicyId == calendar.Id && row.CalendarHolidayId == holiday.Id)
			select new { calendar.Id, From = (DateOnly?) holiday.StartDate, To = (DateOnly?) holiday.EndDate };
		// One row without dates per calendar keeps those that have no holiday in the period.
		var calendarsOnly = selected.Select(x => new { x.Id, From = (DateOnly?) null, To = (DateOnly?) null });
		var rows = await AsyncExecuter.ToListAsync(
			from calendar in selected
			join holiday in included.Concat(linked).Concat(calendarsOnly) on calendar.Id equals holiday.Id
			select new { Calendar = calendar, holiday.From, holiday.To }, cancellationToken);
		return rows.GroupBy(x => x.Calendar.Id).ToDictionary(x => x.Key, x => new WorkCalendarPeriod(x.First().Calendar,
			x.Where(row => row.From.HasValue).Select(row => (row.From!.Value, row.To!.Value)).ToList()));
	}

	public async Task<List<Holiday>> GetIncludedAsync(Guid calendarId, int year, int month,
		CancellationToken cancellationToken = default)
	{
		var calendar = await calendars.Value.GetAsync(calendarId, includeDetails: false, cancellationToken: cancellationToken);
		var rows = await GetAsync(calendar.AcademicYearId, calendar, cancellationToken);
		return IncludedInMonth(rows, year, month);
	}

	internal List<Holiday> IncludedInMonth(IEnumerable<WorkCalendarHoliday> rows, int year, int month)
	{
		var first = new DateOnly(year, month, 1);
		var last = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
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

/// <summary>A work calendar with the holidays that fall in one period.</summary>
public sealed class WorkCalendarPeriod(WorkCalendarPolicy calendar, IReadOnlyCollection<(DateOnly From, DateOnly To)> holidays)
{
	private readonly IReadOnlyList<int> weeklyOffs = calendar.GetCustomWeeklyOffs();

	public WorkCalendarPolicy Calendar => calendar;

	/// <summary>Only meaningful for a date inside the period.</summary>
	public bool IsWorkingDay(DateOnly date) =>
		!PayrollMonthCalendar.IsWeeklyOff(date.DayOfWeek, calendar.WeeklyOffPattern, weeklyOffs) &&
		!holidays.Any(holiday => holiday.From <= date && holiday.To >= date);
}
