using System;
using System.Globalization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Attendance;

namespace ShikshaMitra.Students.Notifications;

internal sealed record StudentLowAttendanceDigestWindow(DateOnly Start, DateTimeOffset OccurrenceAt, DateTimeOffset ExpiresAt)
{
	private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(new AttendancePolicyOptions().SchoolTimeZone);
	private static readonly TimeOnly SendTime = new(9, 0);

	public DateOnly End => Start.AddDays(6);
	public string Revision => IsoDate(Start);

	public static StudentLowAttendanceDigestWindow? DueAt(DateTimeOffset now)
	{
		var monday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime);
		if (monday.DayOfWeek != DayOfWeek.Monday || monday.DayNumber < 7) return null;
		var occurrence = NotificationDeliveryTimingPolicy.Boundary(monday.ToDateTime(SendTime), Zone, later: false);
		if (now < occurrence) return null;
		var expires = NotificationDeliveryTimingPolicy.Boundary(monday.AddDays(1).ToDateTime(TimeOnly.MinValue), Zone, later: false);
		return new(monday.AddDays(-7), occurrence, expires);
	}

	internal static DateOnly? ReadRevision(string? revision) =>
		DateOnly.TryParseExact(revision, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) &&
		start.DayOfWeek == DayOfWeek.Monday && start.DayNumber <= DateOnly.MaxValue.DayNumber - 6 ? start : null;

	public (DateOnly From, DateOnly To)? Clip(DateTime yearStart, DateTime yearEnd)
	{
		var first = DateOnly.FromDateTime(yearStart);
		var last = DateOnly.FromDateTime(yearEnd);
		var from = Start > first ? Start : first;
		var to = End < last ? End : last;
		return from <= to ? (from, to) : null;
	}

	internal static string IsoDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
