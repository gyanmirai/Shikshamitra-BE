using System;
using System.Globalization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Attendance;

namespace ShikshaMitra.Students.Notifications;

internal sealed record StudentRegisterReminderWindow(DateOnly Date, DateTimeOffset OccurrenceAt, DateTimeOffset ExpiresAt)
{
	private static readonly AttendancePolicyOptions Policy = new AttendancePolicy().Defaults;
	private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(Policy.SchoolTimeZone);
	private static readonly TimeOnly Cutoff = TimeOnly.ParseExact(Policy.MarkingCutoff, "HH:mm", CultureInfo.InvariantCulture);

	public string Revision => Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	public DateTime SchoolDate => Date.ToDateTime(TimeOnly.MinValue);

	public static StudentRegisterReminderWindow From(DateTimeOffset now)
	{
		var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime);
		var cutoff = NotificationDeliveryTimingPolicy.Boundary(date.ToDateTime(Cutoff), Zone, later: false);
		var nextDay = NotificationDeliveryTimingPolicy.Boundary(date.AddDays(1).ToDateTime(TimeOnly.MinValue), Zone, later: false);
		return new(date, cutoff, nextDay);
	}

	public bool IsDue(DateTimeOffset now) => now >= OccurrenceAt && now < ExpiresAt;

	public static string LockKey(Guid divisionId, DateOnly date) =>
		$"student-attendance-register:{divisionId:N}:{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
}
