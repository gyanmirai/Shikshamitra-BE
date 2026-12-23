using System.Collections.Generic;
using System;
using ShikshaMitra.HR.Calendar.EventTypes;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Calendar;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Application.Contracts.HR.Calendar.CalendarView;

public class CalendarItemDetailsDto
{
	public bool IsRecurring { get; set; }
	public string? RecurrenceJson { get; set; }
	public Guid Id { get; set; }
	public CalendarItemType CalendarItemType { get; set; }
	public int Status { get; set; }
	public string Title { get; set; } = string.Empty;

	public DateTimeOffset? Date { get; set; }
	public CalendarItemTimeDto? Time { get; set; }
	public int? AudienceCount { get; set; }
	public EventTypeDto? EventType { get; set; }
	public HolidayTypeDto? HolidayType { get; set; }
	public EventMode? Mode { get; set; }
	public CalendarVenueDto? Venue { get; set; }
	public string? Description { get; set; }
}

public class CalendarItemTimeDto
{
	public string? StartTime { get; set; }
	public string? EndTime { get; set; }
}

public class CalendarVenueDto
{
	public string Type { get; set; } = string.Empty;

	public string? MeetingLink { get; set; }
	public string? Address { get; set; }
}

public class CalendarViewItemDto
{
	public bool IsRecurring { get; set; }
	public string? RecurrenceJson { get; set; }
	public Guid Id { get; set; }
	public string Title { get; set; } = string.Empty;

	public CalendarItemType CalendarItemType { get; set; }
	public bool IsMeeting { get; set; }
	public string Color { get; set; } = string.Empty;

	public string TypeName { get; set; } = string.Empty;

	public string? Description { get; set; }
	public string? Mode { get; set; }
	public string? Venue { get; set; }
	public string? StartTime { get; set; }
	public string? EndTime { get; set; }
	public int AudienceCount { get; set; }
	public int Status { get; set; }
	public DateTimeOffset StartDate { get; set; }
	public DateTimeOffset EndDate { get; set; }
}

public class GetCalendarViewRequestDto : PagedAndSortedResultRequestDto
{
	public Guid AcademicYearId { get; set; }
	public DateTimeOffset? VisibleStart { get; set; }
	public DateTimeOffset? VisibleEnd { get; set; }
	public List<Guid>? EventTypeIds { get; set; }
	public List<Guid>? HolidayTypeIds { get; set; }
	public int? Status { get; set; }
	public List<int>? Statuses { get; set; }
	public string? Search { get; set; }
}
