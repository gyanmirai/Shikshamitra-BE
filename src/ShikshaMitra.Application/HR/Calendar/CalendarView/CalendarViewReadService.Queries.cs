using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Application.Contracts.HR.Calendar.CalendarView;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Calendar.Holidays;

namespace ShikshaMitra.Application.HR.Calendar.CalendarView;

public partial class CalendarViewReadService
{
	private async Task<IQueryable<Event>> GetEventsAsync(GetCalendarViewRequestDto input)
	{
		var eventQuery = await eventRepository.GetQueryableAsync();
		eventQuery = eventQuery.Where(e => e.AcademicYearId == input.AcademicYearId);

		if (input.EventTypeIds != null && input.EventTypeIds.Count > 0)
		{
			eventQuery = eventQuery.Where(e => input.EventTypeIds.Contains(e.EventTypeId));
		}

		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			eventQuery = eventQuery.Where(e => e.Title.Contains(input.Search));
		}

		return eventQuery;
	}

	private async Task<IQueryable<Holiday>> GetHolidaysAsync(GetCalendarViewRequestDto input)
	{
		var holidayQuery = await holidayRepository.GetQueryableAsync();
		holidayQuery = holidayQuery.Where(h => h.AcademicYearId == input.AcademicYearId);

		if (input.HolidayTypeIds != null && input.HolidayTypeIds.Count > 0)
		{
			holidayQuery = holidayQuery.Where(h => input.HolidayTypeIds.Contains(h.HolidayTypeId));
		}

		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			holidayQuery = holidayQuery.Where(h => h.HolidayName.Contains(input.Search));
		}

		return holidayQuery;
	}

	private static IReadOnlyCollection<int> GetRequestedStatuses(GetCalendarViewRequestDto input)
	{
		if (input.Statuses is { Count: > 0 })
		{
			var requested = input.Statuses.Distinct().ToArray();
			return requested.Contains(0) && requested.Contains(1) && requested.Contains(2)
				? Array.Empty<int>()
				: requested;
		}

		return input.Status.HasValue ? new[] { input.Status.Value } : Array.Empty<int>();
	}
}
