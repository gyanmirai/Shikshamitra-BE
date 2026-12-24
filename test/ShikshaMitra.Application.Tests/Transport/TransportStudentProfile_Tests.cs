using System;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportStudentProfile_Tests
{
	[Fact]
	public void Unknown_legacy_service_does_not_fabricate_journey_directions()
	{
		var stop = Guid.NewGuid();
		TransportStudentProfileAppService.SelectStops(null, null, stop, null).ShouldBe((null, null, null));
		TransportStudentProfileAppService.SelectStops(null, null, stop, "Both").ShouldBe((stop, stop, "Both"));
		var drop = Guid.NewGuid();
		TransportStudentProfileAppService.SelectStops(stop, drop, stop, "Pickup").ShouldBe((stop, drop, "Both"));
	}

	[Fact]
	public void Active_assignment_uses_exclusive_end_date_and_future_assignment_remains_scheduled()
	{
		var effectiveFrom = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
		var effectiveTo = effectiveFrom.AddDays(3);
		var assignment = new TransportMemberRouteAssignment(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(),
			Guid.NewGuid(), Guid.NewGuid(), null, effectiveFrom.AddHours(10), null, null);
		assignment.Close(effectiveTo.AddHours(10), null);
		TransportStudentProfileAppService.AssignmentStatus(assignment, effectiveFrom.AddDays(-1)).ShouldBe("Scheduled");
		TransportStudentProfileAppService.AssignmentStatus(assignment, effectiveFrom).ShouldBe("Active");
		TransportStudentProfileAppService.AssignmentStatus(assignment, effectiveTo).ShouldBe("Ended");
	}

	[Fact]
	public void Seat_labels_match_physical_layout_numbering()
	{
		var layout = new TransportSeatLayoutDefinition(6, 2, 2, "RowLetter", "Right", "Left", 5, []);
		TransportStudentProfileJourneyReader.SeatLabel(layout, 6, 5).ShouldBe("6E");
		TransportStudentProfileJourneyReader.SeatLabel(layout with { Numbering = "Numeric" }, 6, 5).ShouldBe("25");
	}

	[Fact]
	public void Attendance_depends_on_recorded_rider_state()
	{
		var stop = Guid.NewGuid();
		var rider = new TransportAttendanceRider(Guid.NewGuid(), "Student", null, null, stop, Guid.NewGuid());
		var row = new TransportStudentProfileJourneyReader.AttendanceRow(Guid.NewGuid(), new DateOnly(2026, 6, 1),
			Guid.NewGuid(), "Pickup", rider);
		row.Status.ShouldBe("NotRecorded");
		(row with { Rider = rider with { BoardedAt = DateTimeOffset.UtcNow } }).Status.ShouldBe("Boarded");
		(row with { Rider = rider with { BoardedAt = DateTimeOffset.UtcNow, DroppedAt = DateTimeOffset.UtcNow } }).Status.ShouldBe("DroppedOff");
		(row with { Rider = rider with { DidNotRideReason = "Reported absent" } }).Status.ShouldBe("DidNotRide");
		(row with { Rider = rider with { FlagReason = "Review required" } }).Status.ShouldBe("Flagged");
	}
}
