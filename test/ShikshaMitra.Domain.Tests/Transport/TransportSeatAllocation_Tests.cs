using System;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportSeatAllocation_Tests
{
	[Fact]
	public void Only_passenger_positions_are_assignable_including_the_full_width_rear_row()
	{
		var layout = new TransportSeatLayoutDefinition(6, 2, 2, "RowLetter", "Right", "Left", 5,
			[new(1, 1, "Staff"), new(6, 4, "Unavailable")]);
		TransportSeatAllocation.IsPassengerPosition(layout, 6, 5).ShouldBeTrue();
		TransportSeatAllocation.IsPassengerPosition(layout, 1, 1).ShouldBeFalse();
		TransportSeatAllocation.IsPassengerPosition(layout, 6, 4).ShouldBeFalse();
		TransportSeatAllocation.IsPassengerPosition(layout, 2, 5).ShouldBeFalse();
	}

	[Fact]
	public void Release_preserves_the_original_effective_start_and_history()
	{
		var start = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
		var assignment = new TransportSeatAllocation(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
			Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Pickup", 3, 1, start, null);
		assignment.Close(start.AddDays(2));
		assignment.EffectiveFrom.ShouldBe(start);
		assignment.EffectiveTo.ShouldBe(start.AddDays(2));
	}
}
