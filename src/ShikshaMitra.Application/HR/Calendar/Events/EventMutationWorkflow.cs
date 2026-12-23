using System;
using System.Threading.Tasks;
using ShikshaMitra.Application.Contracts.HR.Calendar.Events;
using ShikshaMitra.Common.Files;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Calendar.EventTypes;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Uow;

namespace ShikshaMitra.Application.HR.Calendar.Events;

[RemoteService(false)]
public class EventMutationWorkflow(
	IEventRepository eventRepository,
	IFileStorageAppService fileStorage,
	EventReadService eventReadService,
	IRepository<EventType, Guid> eventTypeRepository,
	ICommunicationSettingsLock settingsLock)
	: ApplicationService, ITransientDependency
{
	[UnitOfWork(true)]
	public virtual async Task<EventDto> CreateAsync(CreateUpdateEventDto input)
	{
		await AcquireTypeLockAsync();
		await EventPoster.ValidateAsync(fileStorage, input.Poster);
		var eventType = await SelectEventTypeAsync(input.EventTypeId);
		var entity = CreateEvent(input, eventType);

		await eventRepository.InsertAsync(entity);
		var eventDto = ObjectMapper.Map<Event, EventDto>(entity);
		eventDto.Status = (int)entity.GetStatus(CurrentInstant());
		eventDto.EventType = ObjectMapper.Map<EventType, EventTypeDto>(eventType);

		return eventDto;
	}

	[UnitOfWork(true)]
	public virtual async Task<EventDto> UpdateAsync(Guid id, CreateUpdateEventDto input)
	{
		await AcquireTypeLockAsync();
		var entity = await eventReadService.GetVisibleEntityAsync(id);
		if (entity.Poster != input.Poster) await EventPoster.ValidateAsync(fileStorage, input.Poster);
		var eventType = await SelectEventTypeAsync(input.EventTypeId, entity.EventTypeId);

		UpdateEvent(entity, input, eventType);
		entity.EventTypeId = input.EventTypeId;

		await eventRepository.UpdateAsync(entity);
		var eventDto = ObjectMapper.Map<Event, EventDto>(entity);
		eventDto.Status = (int)entity.GetStatus(CurrentInstant());
		eventDto.EventType = ObjectMapper.Map<EventType, EventTypeDto>(eventType);

		return eventDto;
	}

	private Task AcquireTypeLockAsync() =>
		settingsLock.AcquireAsync(CurrentTenant.Id ?? Guid.Empty, "event-types");

	private async Task<EventType> SelectEventTypeAsync(Guid eventTypeId, Guid? existingTypeId = null)
	{
		var eventType = await eventTypeRepository.FindAsync(eventTypeId)
			?? throw new BusinessException(HRErrorCodes.EventTypeNotFound);
		if (!eventType.IsActive && eventTypeId != existingTypeId)
			throw new BusinessException(CommunicationSettingRules.Archived);
		if (!eventType.HasBeenUsed)
		{
			eventType.HasBeenUsed = true;
			await eventTypeRepository.UpdateAsync(eventType);
		}

		return eventType;
	}

	private Event CreateEvent(CreateUpdateEventDto input, EventType eventType)
	{
		if (eventType.IsMeeting)
		{
			EnsureMeetingDateExists(input.MeetingDate);

			return Event.CreateMeetingEvent(
				CurrentTenant.Id,
				input.AcademicYearId,
				input.Title,
				input.EventTypeId,
				new DateTimeOffset(input.MeetingDate!.Value.Date, TimeSpan.Zero),
				input.StartTime,
				input.EndTime,
				input.Description,
				input.Poster,
				input.Mode,
				input.Venue,
				input.IsRecurring,
				input.RecurrenceJson,
				input.AudienceIds);
		}

		EnsureMeetingDateAbsent(input.MeetingDate);
		EnsureDateRangeExists(input.StartDate, input.EndDate);

		return Event.CreateEvent(
			CurrentTenant.Id,
			input.AcademicYearId,
			input.Title,
			input.EventTypeId,
			input.StartDate!.Value.ToUniversalTime(),
			input.EndDate!.Value.ToUniversalTime(),
			input.StartTime,
			input.EndTime,
			input.Description,
			input.Poster,
			input.Mode,
			input.Venue,
			input.IsRecurring,
			input.RecurrenceJson,
			input.AudienceIds);
	}

	private static void UpdateEvent(Event entity, CreateUpdateEventDto input, EventType eventType)
	{
		if (eventType.IsMeeting)
		{
			EnsureMeetingDateExists(input.MeetingDate);

			entity.UpdateMeetingEvent(
				input.Title,
				new DateTimeOffset(input.MeetingDate!.Value.Date, TimeSpan.Zero),
				input.StartTime,
				input.EndTime,
				input.Description,
				input.Poster,
				input.Mode,
				input.Venue,
				input.IsRecurring,
				input.RecurrenceJson,
				input.AudienceIds);
			return;
		}

		EnsureMeetingDateAbsent(input.MeetingDate);
		EnsureDateRangeExists(input.StartDate, input.EndDate);

		entity.UpdateEvent(
			input.Title,
			input.StartDate!.Value.ToUniversalTime(),
			input.EndDate!.Value.ToUniversalTime(),
			input.StartTime,
			input.EndTime,
			input.Description,
			input.Poster,
			input.Mode,
			input.Venue,
			input.IsRecurring,
			input.RecurrenceJson,
			input.AudienceIds);
	}

	private static void EnsureMeetingDateExists(DateTimeOffset? meetingDate)
	{
		if (!meetingDate.HasValue)
		{
			throw new BusinessException(HRErrorCodes.EventMeetingDateRequired);
		}
	}

	private static void EnsureMeetingDateAbsent(DateTimeOffset? meetingDate)
	{
		if (meetingDate.HasValue)
		{
			throw new BusinessException(HRErrorCodes.EventMeetingDateNotAllowed);
		}
	}

	private static void EnsureDateRangeExists(DateTimeOffset? startDate, DateTimeOffset? endDate)
	{
		if (!startDate.HasValue || !endDate.HasValue)
		{
			throw new BusinessException(HRErrorCodes.EventDateRangeRequired);
		}

		if (endDate.Value <= startDate.Value)
		{
			throw new BusinessException(HRErrorCodes.EventDateRangeInvalid);
		}
	}

	private DateTimeOffset CurrentInstant() =>
		new(Clock.Now.ToUniversalTime(), TimeSpan.Zero);
}
