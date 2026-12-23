using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Application.Contracts.HR.Calendar.CalendarView;
using ShikshaMitra.HR.Calendar;
using ShikshaMitra.HR.Calendar.EventTypes;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Calendar.HolidayTypes;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Event = ShikshaMitra.HR.Calendar.Events.Event;
using Volo.Abp;

namespace ShikshaMitra.Application.HR.Calendar.CalendarView;

[RemoteService(false)]
public class CalendarViewReadService(
	IEventRepository eventRepository,
	IHolidayRepository holidayRepository,
	IRepository<EventType, Guid> eventTypeRepository,
	IHolidayTypeRepository holidayTypeRepository,
	CalendarViewVisibilityService visibilityService) : ApplicationService, ITransientDependency
{
	private sealed record PageKey(Guid Id, bool IsEvent, DateTimeOffset? Meeting = null);

	public async Task<PagedResultDto<CalendarViewItemDto>> GetViewAsync(GetCalendarViewRequestDto input)
	{
		var range = VisibleCalendarRange.Create(input.VisibleStart, input.VisibleEnd);
		var now = CurrentInstant();
		var today = CurrentBusinessDate();
		var visibility = await visibilityService.ResolveAsync(input.AcademicYearId);
		var eventQuery = await GetEventsAsync(input);
		var holidayQuery = await GetHolidaysAsync(input);
		if (range != null)
		{
			eventQuery = range.Filter(eventQuery);
			holidayQuery = range.Filter(holidayQuery);
		}
		var statuses = GetRequestedStatuses(input);
		var eligibleEvents = eventQuery;
		var eligibleHolidays = holidayQuery;
		var occurrences = new Dictionary<Guid, DateTimeOffset[]>();

		// Audience IDs use a JSON value converter and status comes from the domain.
		// For scoped or status-filtered requests, read only the fields needed to find eligible keys.
		var needsAudienceOrStatus = !visibility.IsAdmin || statuses.Count > 0;
		if (needsAudienceOrStatus || range != null)
		{
			var eventCandidates = await AsyncExecuter.ToListAsync(eventQuery.Select(e =>
				new { e.Id, e.AudienceIds, e.MeetingDate, e.StartDate, e.EndDate, e.IsRecurring,
					Schedule = range != null && e.IsRecurring ? e.RecurrenceJson : null }));
			var eventIds = new List<Guid>();
			foreach (var e in eventCandidates)
			{
				if (!CalendarViewVisibilityService.CanView(visibility, e.AudienceIds)) continue;
				if (range != null && e.IsRecurring && e.MeetingDate is { } meeting)
				{
					var dates = range.MeetingDates(meeting, e.Schedule)
						.Where(day => statuses.Count == 0 || statuses.Contains((int)Event.ResolveStatus(day, null, null, now)))
						.ToArray();
					if (dates.Length == 0) continue;
					occurrences.Add(e.Id, dates);
				}
				else if ((range != null && !range.Includes(e.MeetingDate, e.StartDate, e.EndDate)) ||
					(statuses.Count > 0 && !statuses.Contains((int)Event.ResolveStatus(e.MeetingDate, e.StartDate, e.EndDate, now))))
					continue;
				eventIds.Add(e.Id);
			}
			eligibleEvents = eventQuery.Where(e => Enumerable.Contains(eventIds, e.Id));
		}
		if (needsAudienceOrStatus)
		{
			var holidayCandidates = await AsyncExecuter.ToListAsync(holidayQuery.Select(h =>
				new { h.Id, h.AudienceIds, h.StartDate, h.EndDate }));
			var holidayIds = holidayCandidates.Where(h =>
				CalendarViewVisibilityService.CanView(visibility, h.AudienceIds) &&
				(statuses.Count == 0 || statuses.Contains((int)Holiday.ResolveStatus(h.StartDate, h.EndDate, today))))
				.Select(h => h.Id).ToArray();
			eligibleHolidays = holidayQuery.Where(h => Enumerable.Contains(holidayIds, h.Id));
		}

		var keys = eligibleEvents.Select(e => new { e.Id, e.Title, IsEvent = true })
			.Concat(eligibleHolidays.Select(h => new { h.Id, Title = h.HolidayName, IsEvent = false }));
		var totalCount = await AsyncExecuter.LongCountAsync(keys) + occurrences.Values.Sum(dates => dates.LongLength - 1);
		if (totalCount <= input.SkipCount)
			return new PagedResultDto<CalendarViewItemDto>(totalCount, []);

		var ordered = string.Equals(input.Sorting, "title desc", StringComparison.OrdinalIgnoreCase)
			? keys.OrderByDescending(k => k.Title)
			: keys.OrderBy(k => k.Title);
		var orderedKeys = ordered.ThenBy(k => k.Id).ThenBy(k => k.IsEvent)
			.Select(k => new PageKey(k.Id, k.IsEvent, null));
		var page = await ReadPageAsync(orderedKeys, occurrences, input);
		var pageEvents = page.Where(k => k.IsEvent).Select(k => k.Id).Distinct().ToArray();
		var pageHolidays = page.Where(k => !k.IsEvent).Select(k => k.Id).ToArray();

		List<Event> events = pageEvents.Length == 0 ? [] :
			await AsyncExecuter.ToListAsync(eventQuery.Where(e => Enumerable.Contains(pageEvents, e.Id)));
		List<Holiday> holidays = pageHolidays.Length == 0 ? [] :
			await AsyncExecuter.ToListAsync(holidayQuery.Where(h => Enumerable.Contains(pageHolidays, h.Id)));
		var eventTypes = events.Select(e => e.EventTypeId).Distinct().ToArray();
		var holidayTypes = holidays.Select(h => h.HolidayTypeId).Distinct().ToArray();
		Dictionary<Guid, EventType> eventTypeDict = eventTypes.Length == 0 ? [] :
			(await AsyncExecuter.ToListAsync((await eventTypeRepository.GetQueryableAsync())
				.Where(t => Enumerable.Contains(eventTypes, t.Id)))).ToDictionary(t => t.Id);
		Dictionary<Guid, HolidayType> holidayTypeDict = holidayTypes.Length == 0 ? [] :
			(await AsyncExecuter.ToListAsync((await holidayTypeRepository.GetQueryableAsync())
				.Where(t => Enumerable.Contains(holidayTypes, t.Id)))).ToDictionary(t => t.Id);

		// Recheck visibility in case the audience changed between key selection and the page read.
		var items = events.Where(e => CalendarViewVisibilityService.CanView(visibility, e.AudienceIds))
			.SelectMany(e => ReadDates(e, range).Select(day => new CalendarViewItemDto
			{
				Id = e.Id,
				Title = e.Title,
				CalendarItemType = CalendarItemType.Event,
				IsMeeting = e.MeetingDate.HasValue,
				IsRecurring = e.IsRecurring,
				RecurrenceJson = e.IsRecurring ? e.RecurrenceJson : null,
				Color = eventTypeDict.TryGetValue(e.EventTypeId, out var eventType) ? eventType.Color : string.Empty,
				TypeName = eventType?.Name ?? string.Empty,
				Description = e.Description,
				Mode = e.Mode.ToString(),
				Venue = e.Venue,
				StartTime = e.StartTime,
				EndTime = e.EndTime,
				AudienceCount = e.AudienceIds.Distinct().Count(),
				Status = (int)Event.ResolveStatus(day, e.StartDate, e.EndDate, now),
				StartDate = day ?? e.StartDate ?? now,
				EndDate = day ?? e.EndDate ?? e.StartDate ?? now
			}))
			.Concat(holidays.Where(h => CalendarViewVisibilityService.CanView(visibility, h.AudienceIds)).Select(h => new CalendarViewItemDto
			{
				Id = h.Id,
				Title = h.HolidayName,
				CalendarItemType = CalendarItemType.Holiday,
				Color = holidayTypeDict.TryGetValue(h.HolidayTypeId, out var holidayType) ? holidayType.Color : string.Empty,
				TypeName = holidayType?.Name ?? string.Empty,
				Description = h.Description,
				AudienceCount = h.AudienceIds.Distinct().Count(),
				Status = (int)h.GetStatus(today),
				StartDate = ToDateTimeOffset(h.StartDate),
				EndDate = ToDateTimeOffset(h.EndDate)
			}))
			.Where(i => statuses.Count == 0 || statuses.Contains(i.Status))
			.ToDictionary(i => new PageKey(i.Id, i.CalendarItemType == CalendarItemType.Event,
				range != null && i.IsMeeting && i.IsRecurring ? i.StartDate : null));
		var result = page.Select(k => items.GetValueOrDefault(k))
			.OfType<CalendarViewItemDto>().ToList();
		return new PagedResultDto<CalendarViewItemDto>(totalCount, result);
	}

	private async Task<List<PageKey>> ReadPageAsync(IQueryable<PageKey> orderedKeys,
		Dictionary<Guid, DateTimeOffset[]> occurrences, GetCalendarViewRequestDto input)
	{
		if (occurrences.Count == 0)
			return await AsyncExecuter.ToListAsync(orderedKeys.Skip(input.SkipCount).Take(input.MaxResultCount));

		// Retain database collation across events and holidays. Only narrow keys are needed
		// for the prefix that can overlap this page, never the full meeting payloads.
		var count = (int)Math.Min(int.MaxValue, (long)input.SkipCount + input.MaxResultCount);
		var keys = await AsyncExecuter.ToListAsync(orderedKeys.Take(count));
		return keys.SelectMany(Expand).Skip(input.SkipCount).Take(input.MaxResultCount).ToList();

		IEnumerable<PageKey> Expand(PageKey key)
		{
			if (key.IsEvent && occurrences.TryGetValue(key.Id, out var dates))
			{
				foreach (var day in dates) yield return key with { Meeting = day };
			}
			else yield return key;
		}
	}

	private static IEnumerable<DateTimeOffset?> ReadDates(Event item, VisibleCalendarRange? range)
	{
		if (range != null && item.IsRecurring && item.MeetingDate is { } meeting)
		{
			foreach (var day in range.MeetingDates(meeting, item.RecurrenceJson)) yield return day;
		}
		else if (range == null || range.Includes(item.MeetingDate, item.StartDate, item.EndDate))
			yield return item.MeetingDate;
	}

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

	private DateTimeOffset CurrentInstant() =>
		new(Clock.Now.ToUniversalTime(), TimeSpan.Zero);

	private DateOnly CurrentBusinessDate() =>
		DateOnly.FromDateTime(Clock.Now);

	private static DateTimeOffset ToDateTimeOffset(DateOnly date) =>
		new(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
