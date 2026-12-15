using System;
using ShikshaMitra.Communication.Notifications;
using static ShikshaMitra.Communication.Notifications.FinanceNotificationEventKeys;

namespace ShikshaMitra.Finance.Notifications;

internal sealed record FinanceFeeReminderSchedule(DateTimeOffset StartsAt, DateTimeOffset ExpiresAt)
{
	internal const int DaysBeforeDue = 3;
	internal const int OverdueWindowDays = 3;
	private static readonly TimeOnly SendTime = new(9, 0);

	internal bool Contains(DateTimeOffset now) => StartsAt <= now && now < ExpiresAt;

	internal static FinanceFeeReminderSchedule For(string eventKey, DateOnly dueDate, TimeZoneInfo zone)
	{
		var (start, end) = eventKey switch
		{
			DueSoon => (dueDate.AddDays(-DaysBeforeDue), dueDate.AddDays(1)),
			Overdue => (dueDate.AddDays(1), dueDate.AddDays(OverdueWindowDays + 1)),
			_ => throw new ArgumentOutOfRangeException(nameof(eventKey))
		};
		return new(NotificationDeliveryTimingPolicy.Boundary(start.ToDateTime(SendTime), zone, later: false),
			NotificationDeliveryTimingPolicy.Boundary(end.ToDateTime(TimeOnly.MinValue), zone, later: false));
	}
}
