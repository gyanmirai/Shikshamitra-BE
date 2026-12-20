using System.Collections.Generic;
using System;
using ShikshaMitra.HR.Calendar.EventTypes;
using ShikshaMitra.HR.Calendar.Events;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Application.Contracts.HR.Calendar.Events;

public class CreateUpdateEventDto
{
	public Guid AcademicYearId { get; set; }
	public string Title { get; set; } = string.Empty;

	public Guid EventTypeId { get; set; }
	public string? Description { get; set; }
	public string? Poster { get; set; }
	public EventMode Mode { get; set; } = EventMode.Offline;

	public string? Venue { get; set; }
	public DateTimeOffset? MeetingDate { get; set; }
	public DateTimeOffset? StartDate { get; set; }
	public DateTimeOffset? EndDate { get; set; }
	public string StartTime { get; set; } = string.Empty;

	public string EndTime { get; set; } = string.Empty;

	public bool IsRecurring { get; set; }
	public string? RecurrenceJson { get; set; }
	public List<Guid> AudienceIds { get; set; } = new();

}

public class EventDto : AuditedEntityDto<Guid>
{
	public Guid? TenantId { get; set; }
	public Guid AcademicYearId { get; set; }
	public string Title { get; set; } = string.Empty;

	public Guid EventTypeId { get; set; }
	public EventTypeDto? EventType { get; set; }
	public string? Description { get; set; }
	public string? Poster { get; set; }
	public EventMode Mode { get; set; }
	public string? Venue { get; set; }
	public DateTimeOffset? MeetingDate { get; set; }
	public DateTimeOffset? StartDate { get; set; }
	public DateTimeOffset? EndDate { get; set; }
	public string StartTime { get; set; } = string.Empty;

	public string EndTime { get; set; } = string.Empty;

	public bool IsRecurring { get; set; }
	public string? RecurrenceJson { get; set; }
	public List<Guid> AudienceIds { get; set; } = new();

	public int Status { get; set; }
}

public class GetEventListRequestDto : PagedAndSortedResultRequestDto
{
	public Guid? AcademicYearId { get; set; }
	public string? Search { get; set; }
	public Guid? TypeId { get; set; }
	public int? Mode { get; set; }
	public int? Status { get; set; }
	public DateTimeOffset? FromDate { get; set; }
	public DateTimeOffset? ToDate { get; set; }
}
