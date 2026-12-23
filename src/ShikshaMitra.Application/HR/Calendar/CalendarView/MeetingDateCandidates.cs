using System;
using System.Globalization;
using System.Linq;
using ShikshaMitra.HR.Calendar.Events;

namespace ShikshaMitra.Application.HR.Calendar.CalendarView;

internal static class MeetingDateCandidates
{
	// RecurrenceJson is text and may contain unreadable legacy data. The editor writes
	// ,"repeatUntil":"yyyy-MM-dd"} last. Only prune that exact suffix, whose written ISO
	// date sorts chronologically. Other layouts and legacy UTC timestamps must reach
	// MeetingRecurrence.Parse, which also handles fallback to the original meeting.
	public static IQueryable<Event> OnOrAfter(IQueryable<Event> events, DateTimeOffset from)
	{
		const string field = ",\"repeatUntil\":\"";
		const string closing = "\"}";
		const int dateLength = 10;
		var suffixLength = field.Length + dateLength + closing.Length;
		var day = new DateTimeOffset(from.Date, TimeSpan.Zero);
		var cutoff = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

		return events.Where(e => e.MeetingDate == null || e.MeetingDate >= day ||
			(e.IsRecurring && (e.RecurrenceJson == null ||
				e.RecurrenceJson.Length < suffixLength ||
				!e.RecurrenceJson.EndsWith(closing) ||
				e.RecurrenceJson.Substring(e.RecurrenceJson.Length - suffixLength, field.Length) != field ||
				string.Compare(e.RecurrenceJson.Substring(e.RecurrenceJson.Length - dateLength - closing.Length, dateLength), cutoff) >= 0)));
	}
}
