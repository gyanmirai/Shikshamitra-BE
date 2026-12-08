using System;
using ShikshaMitra.Finance.Notifications;
using Shouldly;
using Xunit;
using static ShikshaMitra.Communication.Notifications.FinanceNotificationEventKeys;

namespace ShikshaMitra.Finance;

public class FinanceFeeReminderSchedule_Tests
{
	private static readonly TimeZoneInfo SchoolZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
	private static readonly DateOnly DueDate = new(2026, 12, 10);

	[Theory]
	[InlineData(DueSoon, 7, 3, 29, false)]
	[InlineData(DueSoon, 7, 3, 30, true)]
	[InlineData(DueSoon, 10, 18, 29, true)]
	[InlineData(DueSoon, 10, 18, 30, false)]
	[InlineData(Overdue, 11, 3, 29, false)]
	[InlineData(Overdue, 11, 3, 30, true)]
	[InlineData(Overdue, 13, 18, 29, true)]
	[InlineData(Overdue, 13, 18, 30, false)]
	public void Uses_school_calendar_boundaries(string eventKey, int day, int hour, int minute, bool eligible)
	{
		var now = new DateTimeOffset(2026, 12, day, hour, minute, 0, TimeSpan.Zero);
		var window = FinanceFeeReminderSchedule.For(eventKey, DueDate, SchoolZone);
		window.Contains(now).ShouldBe(eligible);
	}
}
