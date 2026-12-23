using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Application.Contracts.HR.Calendar.Events;
using ShikshaMitra.Application.HR.Calendar.CalendarView;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Calendar.EventTypes;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;
using Volo.Abp;

namespace ShikshaMitra.Application.HR.Calendar.Events;

[RemoteService(false)]
public class EventReadService(
	IEventRepository eventRepository,
	IRepository<EventType, Guid> eventTypeRepository,
	CalendarViewVisibilityService visibility,
	IAsyncQueryableExecuter asyncExecuter)
	: ApplicationService, ITransientDependency
{
	public async Task<PagedResultDto<EventDto>> GetListAsync(GetEventListRequestDto input)
	{
		var search = input.Search;
		var now = CurrentInstant();
		var query = (await eventRepository.GetQueryableAsync())
			.WhereIf(!search.IsNullOrWhiteSpace(), x => x.Title.Contains(search!))
			.WhereIf(input.AcademicYearId.HasValue, x => x.AcademicYearId == input.AcademicYearId)
			.WhereIf(input.TypeId.HasValue, x => x.EventTypeId == input.TypeId)
			.WhereIf(input.Mode.HasValue, x => (int)x.Mode == input.Mode);

		if (input.FromDate is { } lower)
			query = MeetingDateCandidates.OnOrAfter(query, lower);

		var audience = new CalendarAudienceReadScope(visibility, asyncExecuter);
		query = await audience.ApplyAsync(query, input.AcademicYearId,
			e => new CalendarAudienceKey(e.Id, e.AcademicYearId, e.AudienceIds));
		if (input.FromDate.HasValue || input.ToDate.HasValue)
		{
			var from = input.FromDate is { } start ? DateOnly.FromDateTime(start.Date) : DateOnly.MinValue;
			var to = input.ToDate is { } end ? DateOnly.FromDateTime(end.Date) : DateOnly.MaxValue;
			var candidates = await asyncExecuter.ToListAsync(query.Select(e =>
				new { e.Id, e.MeetingDate, e.StartDate, e.EndDate, Schedule = e.IsRecurring ? e.RecurrenceJson : null }));
			var matching = candidates.Where(e =>
			{
				if (!e.MeetingDate.HasValue)
					return (!input.FromDate.HasValue || (e.EndDate ?? e.StartDate) >= input.FromDate) &&
						(!input.ToDate.HasValue || e.StartDate <= input.ToDate);
				var first = DateOnly.FromDateTime(e.MeetingDate.Value.Date);
				var schedule = MeetingRecurrence.Parse(e.Schedule, first, stored: true);
				return schedule?.Overlaps(from, to) ?? (first >= from && first <= to);
			}).Select(e => e.Id).ToArray();
			query = query.Where(e => Enumerable.Contains(matching, e.Id));
		}
		List<Event> items;
		int totalCount;
		if (input.Status.HasValue || string.Equals(input.Sorting, "status", StringComparison.OrdinalIgnoreCase))
		{
			var filtered = await asyncExecuter.ToListAsync(query);
			if (input.Status.HasValue)
			{
				filtered = filtered.Where(x => (int)x.GetStatus(now) == input.Status.Value).ToList();
			}

			totalCount = filtered.Count;
			items = ApplySorting(filtered, input.Sorting, now).ThenBy(e => e.Id)
				.Skip(input.SkipCount)
				.Take(input.MaxResultCount)
				.ToList();
		}
		else
		{
			totalCount = await asyncExecuter.CountAsync(query);
			items = await asyncExecuter.ToListAsync(
				ApplySorting(query, input.Sorting).ThenBy(e => e.Id)
					.Skip(input.SkipCount)
					.Take(input.MaxResultCount));
		}
		items.RemoveAll(e => !audience.CanView(e.AcademicYearId, e.AudienceIds));
		var eventDtos = ObjectMapper.Map<List<Event>, List<EventDto>>(items);
		ApplyStatuses(items, eventDtos, now);

		await PopulateEventTypesAsync(eventDtos);

		return new PagedResultDto<EventDto>(totalCount, eventDtos);
	}

	public Task<List<EventDto>> GetAllEventsAsync() => ReadEventsAsync(null);

	public Task<List<EventDto>> GetByTypeAsync(Guid typeId) => ReadEventsAsync(typeId);

	private async Task<List<EventDto>> ReadEventsAsync(Guid? typeId)
	{
		var query = (await eventRepository.GetQueryableAsync()).WhereIf(typeId.HasValue, x => x.EventTypeId == typeId);
		var audience = new CalendarAudienceReadScope(visibility, asyncExecuter);
		query = await audience.ApplyAsync(query, null, e => new CalendarAudienceKey(e.Id, e.AcademicYearId, e.AudienceIds));
		var events = await asyncExecuter.ToListAsync(query);
		events.RemoveAll(e => !audience.CanView(e.AcademicYearId, e.AudienceIds));
		var eventDtos = ObjectMapper.Map<List<Event>, List<EventDto>>(events);
		ApplyStatuses(events, eventDtos);
		return eventDtos;
	}

	public Task<PagedResultDto<EventDto>> GetByStatusAsync(GetEventListRequestDto input) =>
		GetListAsync(input);

	internal async Task<Event> GetVisibleEntityAsync(Guid id)
	{
		var entity = await eventRepository.GetAsync(id);
		await new CalendarAudienceReadScope(visibility, asyncExecuter)
			.EnsureVisibleAsync<Event>(id, entity.AcademicYearId, entity.AudienceIds);
		return entity;
	}

	public async Task<EventDto> GetAsync(Guid id)
	{
		var entity = await GetVisibleEntityAsync(id);
		var eventDto = ObjectMapper.Map<Event, EventDto>(entity);
		eventDto.Status = (int)entity.GetStatus(CurrentInstant());
		await PopulateEventTypeAsync(eventDto);
		return eventDto;
	}

	public async Task PopulateEventTypeAsync(EventDto eventDto)
	{
		var eventType = await eventTypeRepository.GetAsync(eventDto.EventTypeId);
		eventDto.EventType = ObjectMapper.Map<EventType, EventTypeDto>(eventType);
	}

	private async Task PopulateEventTypesAsync(List<EventDto> eventDtos)
	{
		var eventTypeIds = eventDtos.Select(e => e.EventTypeId).Distinct().ToList();
		var eventTypes = await asyncExecuter.ToListAsync(
			(await eventTypeRepository.GetQueryableAsync()).Where(et => eventTypeIds.Contains(et.Id)));
		var eventTypeMap = eventTypes.ToDictionary(et => et.Id, et => ObjectMapper.Map<EventType, EventTypeDto>(et));

		foreach (var eventDto in eventDtos)
		{
			if (eventTypeMap.TryGetValue(eventDto.EventTypeId, out var etDto))
			{
				eventDto.EventType = etDto;
			}
		}
	}

	private static IOrderedQueryable<Event> ApplySorting(
		IQueryable<Event> events,
		string? sorting) =>
		sorting switch
		{
			"meetingDate" or "startDate" => events.OrderBy(x => x.MeetingDate ?? x.StartDate),
			"title" => events.OrderBy(x => x.Title),
			"creationTime" => events.OrderByDescending(x => x.CreationTime),
			_ => events.OrderBy(x => x.Title)
		};

	private static IOrderedEnumerable<Event> ApplySorting(
		IEnumerable<Event> events,
		string? sorting,
		DateTimeOffset now) =>
		sorting switch
		{
			"meetingDate" or "startDate" => events.OrderBy(x => x.MeetingDate ?? x.StartDate),
			"title" => events.OrderBy(x => x.Title),
			"creationTime" => events.OrderByDescending(x => x.CreationTime),
			"status" => events.OrderBy(x => x.GetStatus(now)),
			_ => events.OrderBy(x => x.Title)
		};

	private void ApplyStatuses(IReadOnlyList<Event> events, IReadOnlyList<EventDto> eventDtos, DateTimeOffset? now = null)
	{
		var effectiveNow = now ?? CurrentInstant();
		for (var i = 0; i < events.Count && i < eventDtos.Count; i++)
		{
			eventDtos[i].Status = (int)events[i].GetStatus(effectiveNow);
		}
	}

	private DateTimeOffset CurrentInstant() =>
		new(Clock.Now.ToUniversalTime(), TimeSpan.Zero);
}
