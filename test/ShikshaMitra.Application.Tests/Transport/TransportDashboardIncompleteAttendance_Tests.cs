using System;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportDashboardIncompleteAttendance_Tests
{
	[Fact]
	public void An_unrecorded_scheduled_service_is_due_only_after_its_published_end_time()
	{
		var date = new DateOnly(2026, 12, 17);
		var trip = new TransportScheduledTrip(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
			"Morning", "Pickup", [(int)date.DayOfWeek], new(7, 0), new(8, 0), 10, null, null, null, false);
		trip.Publish(date.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
		TransportDashboardTasksAppService.IsDueScheduledService(trip, date, new(7, 59), TimeZoneInfo.Utc).ShouldBeFalse();
		TransportDashboardTasksAppService.IsDueScheduledService(trip, date, new(8, 0), TimeZoneInfo.Utc).ShouldBeTrue();
		TransportDashboardTasksAppService.IsDueScheduledService(trip, date.AddDays(1), new(9, 0), TimeZoneInfo.Utc).ShouldBeFalse();
	}
}
