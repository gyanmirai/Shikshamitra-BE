using System;
using System.Text.Json;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportAttendanceRun_Tests
{
	private readonly Guid actor = Guid.NewGuid();
	private readonly Guid riderId = Guid.NewGuid();
	private readonly Guid boardingStop = Guid.NewGuid();
	private readonly Guid dropStop = Guid.NewGuid();
	private readonly DateTimeOffset now = new(2026, 12, 17, 7, 0, 0, TimeSpan.Zero);

	[Fact]
	public void Requires_boarding_drop_off_and_bus_check()
	{
		var run = CreateRun();

		Should.Throw<BusinessException>(() => run.Mark(riderId, dropStop, "DropOff", null, actor, now))
			.Code.ShouldBe(TransportErrorCodes.AttendanceInvalid);
		run.Mark(riderId, boardingStop, "Board", null, actor, now);
		Should.Throw<BusinessException>(() => run.Close(true, actor, now))
			.Code.ShouldBe(TransportErrorCodes.AttendanceIncomplete);
		run.Mark(riderId, dropStop, "DropOff", null, actor, now.AddMinutes(30));
		Should.Throw<BusinessException>(() => run.Close(false, actor, now))
			.Code.ShouldBe(TransportErrorCodes.AttendanceIncomplete);

		run.Close(true, actor, now.AddMinutes(31));

		run.ClosedAt.ShouldBe(now.AddMinutes(31));
		Should.Throw<BusinessException>(() => run.Mark(riderId, dropStop, "Flag", "Late", actor, now))
			.Code.ShouldBe(TransportErrorCodes.AttendanceInvalid);
	}

	[Fact]
	public void Saves_exception_history_and_requires_flags_to_be_cleared()
	{
		var run = CreateRun();
		run.Mark(riderId, boardingStop, "DidNotRide", "Family ride", actor, now);
		run.Mark(riderId, boardingStop, "UndoDidNotRide", "Student arrived", actor, now);
		run.GetRiders()[0].DidNotRideReason.ShouldBeNull();
		run.Mark(riderId, boardingStop, "DidNotRide", "Left with guardian", actor, now);
		run.Mark(riderId, boardingStop, "Flag", "Check with office", actor, now);
		Should.Throw<BusinessException>(() => run.Close(true, actor, now))
			.Code.ShouldBe(TransportErrorCodes.AttendanceIncomplete);

		run.Mark(riderId, boardingStop, "ClearFlag", "Office confirmed", actor, now);
		run.Close(true, actor, now);

		var events = JsonSerializer.Deserialize<TransportAttendanceEvent[]>(run.EventsJson)!;
		events.Length.ShouldBe(7);
		events[^2].UserId.ShouldBe(actor);
		events[^2].Reason.ShouldBe("Office confirmed");
	}

	[Fact]
	public void Corrects_boarding_and_drop_off_with_a_reason_before_closing()
	{
		var run = CreateRun();
		run.Mark(riderId, boardingStop, "Board", null, actor, now);
		run.Mark(riderId, dropStop, "DropOff", null, actor, now);
		Should.Throw<BusinessException>(() => run.Mark(riderId, boardingStop, "UndoBoarding", "Incorrect rider", actor, now))
			.Code.ShouldBe(TransportErrorCodes.AttendanceInvalid);
		Should.Throw<BusinessException>(() => run.Mark(riderId, dropStop, "UndoDropOff", null, actor, now))
			.Code.ShouldBe(TransportErrorCodes.AttendanceInvalid);

		run.Mark(riderId, dropStop, "UndoDropOff", "Incorrect rider", actor, now);
		run.Mark(riderId, boardingStop, "UndoBoarding", "Incorrect rider", actor, now);

		run.GetRiders()[0].BoardedAt.ShouldBeNull();
		run.GetRiders()[0].DroppedAt.ShouldBeNull();
		Should.Throw<BusinessException>(() => run.Close(true, actor, now))
			.Code.ShouldBe(TransportErrorCodes.AttendanceIncomplete);
	}

	private TransportAttendanceRun CreateRun()
	{
		var tenantId = Guid.NewGuid();
		var trip = new TransportScheduledTrip(Guid.NewGuid(), tenantId, Guid.NewGuid(), Guid.NewGuid(), "Morning",
			"Pickup", [4], new(7, 0), new(7, 30), 12, null, null, null, false);
		return new TransportAttendanceRun(Guid.NewGuid(), tenantId, Guid.NewGuid(), trip, new(2026, 12, 17),
			"Lake Road", null, [new(boardingStop, "Lake Stop", null, true), new(dropStop, "School gate", null, false)],
			[new(riderId, "Sample Student", null, null, boardingStop, dropStop)], actor, now);
	}
}
