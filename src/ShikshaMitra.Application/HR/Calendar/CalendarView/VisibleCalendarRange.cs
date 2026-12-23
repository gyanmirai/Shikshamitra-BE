using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Calendar.Holidays;
using Volo.Abp.Validation;

namespace ShikshaMitra.Application.HR.Calendar.CalendarView;

internal sealed record VisibleCalendarRange(DateTimeOffset Start, DateTimeOffset End)
{
	public static VisibleCalendarRange? Create(DateTimeOffset? start, DateTimeOffset? end)
	{
		if (start is null && end is null) return null; // Annual dashboard.
		if (!start.HasValue || !end.HasValue ||
			start.Value.TimeOfDay != TimeSpan.Zero || end.Value.TimeOfDay != TimeSpan.Zero ||
			end.Value <= start.Value || (end.Value.Date - start.Value.Date).Days is < 1 or > 42)
		{
			throw new AbpValidationException("Specify both calendar boundaries at local midnight for one to 42 days.");
		}

		return new(start.Value, end.Value);
	}

	public IQueryable<Holiday> Filter(IQueryable<Holiday> holidays)
	{
		var first = DateOnly.FromDateTime(Start.Date);
		var afterLast = DateOnly.FromDateTime(End.Date);
		return holidays.Where(h => h.StartDate < afterLast && h.EndDate >= first);
	}

	public IQueryable<Event> Filter(IQueryable<Event> events)
	{
		// Meeting days and legacy dates with separate clocks use written days. Ordinary events
		// use instants. Restrict both in SQL before resolving ambiguous boundary rows.
		var firstDay = new DateTimeOffset(Start.Date, TimeSpan.Zero);
		var afterLastDay = new DateTimeOffset(End.Date, TimeSpan.Zero);
		var earliest = Start < firstDay ? Start.ToUniversalTime() : firstDay;
		var latest = End > afterLastDay ? End.ToUniversalTime() : afterLastDay;
		return events.Where(e =>
			((e.IsRecurring || e.MeetingDate >= firstDay) && e.MeetingDate < afterLastDay) ||
			(e.MeetingDate == null && e.StartDate < latest && (e.EndDate ?? e.StartDate) >= earliest));
	}

	public IEnumerable<DateTimeOffset> MeetingDates(DateTimeOffset meeting, string? json)
	{
		var first = DateOnly.FromDateTime(meeting.Date);
		var schedule = MeetingRecurrence.Parse(json, first, stored: true);
		// Older unsupported schedules still show their saved meeting, never guessed repeats.
		if (schedule == null)
		{
			if (Includes(meeting, null, null)) yield return meeting;
			yield break;
		}

		// Never enumerate from the start of the series. The visible interval has at most 42 days.
		var from = DateOnly.FromDateTime(Start.Date);
		var until = DateOnly.FromDateTime(End.Date);
		for (var day = from; day < until; day = day.AddDays(1))
		{
			if (schedule.Includes(day))
				yield return new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
		}
	}

	public bool Includes(DateTimeOffset? meeting, DateTimeOffset? start, DateTimeOffset? end)
	{
		if (meeting.HasValue) return meeting.Value.Date >= Start.Date && meeting.Value.Date < End.Date;
		if (!start.HasValue) return false;
		var finish = end ?? start.Value;
		if (start.Value.TimeOfDay == TimeSpan.Zero && finish.TimeOfDay == TimeSpan.Zero)
			return start.Value.Date < End.Date && finish.Date >= Start.Date;

		return start.Value < End && (finish > Start || start.Value == Start);
	}
}
