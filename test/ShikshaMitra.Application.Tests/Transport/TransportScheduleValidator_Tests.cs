using System;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportScheduleValidator_Tests
{
	private static readonly TimeOnly Start = new(7, 0);
	private static readonly TimeOnly End = new(8, 0);

	[Theory]
	[InlineData(null, null)]
	[InlineData(null, "07:35")]
	[InlineData("07:35", null)]
	[InlineData("07:35", "07:40")]
	public void ValidateSchedule_Should_Accept_Independent_Optional_Stop_Times(string? arrival, string? departure)
	{
		TransportScheduleValidator.ValidateSchedule(
			new SaveTransportScheduledTripDto { Direction = "Pickup", OperatingDays = [1], SeatCapacity = 24 }, Start, End,
			[Stop(1, "07:15", "07:20"), Stop(2, arrival, departure), Stop(3, "07:40", null)]);
	}

	[Theory]
	[InlineData(null, "07:19")]
	[InlineData(null, "08:01")]
	[InlineData("07:19", null)]
	[InlineData("07:40", "07:35")]
	public void ValidateSchedule_Should_Reject_Invalid_Times_After_A_Blank_Stop(string? arrival, string? departure)
	{
		var error = Should.Throw<BusinessException>(() => TransportScheduleValidator.ValidateSchedule(
			new SaveTransportScheduledTripDto { Direction = "Pickup", OperatingDays = [1], SeatCapacity = 24 }, Start, End,
			[Stop(1, "07:15", "07:20"), Stop(2, null, null), Stop(3, arrival, departure)]));

		error.Code.ShouldBe(TransportErrorCodes.RouteScheduleInvalid);
	}

	[Fact]
	public void IsReady_Should_Require_The_Trip_Window_Days_Capacity_And_Stops_With_Optional_Stop_Times()
	{
		var tripId = Guid.NewGuid();
		var stops = new[] { new TransportScheduledTripStop(Guid.NewGuid(), null, tripId, Guid.NewGuid(), 1, null, null) };

		TransportScheduleValidator.IsReady(Trip([1], Start, End, 24), stops).ShouldBeTrue();
		TransportScheduleValidator.IsReady(Trip([], Start, End, 24), stops).ShouldBeFalse();
		TransportScheduleValidator.IsReady(Trip([1], null, End, 24), stops).ShouldBeFalse();
		TransportScheduleValidator.IsReady(Trip([1], Start, null, 24), stops).ShouldBeFalse();
		TransportScheduleValidator.IsReady(Trip([1], Start, End, null), stops).ShouldBeFalse();
		TransportScheduleValidator.IsReady(Trip([1], Start, End, 24), []).ShouldBeFalse();
		TransportScheduleValidator.IsReady(Trip([1], Start, End, 24, needsReview: true), stops).ShouldBeFalse();

		TransportScheduledTrip Trip(int[] days, TimeOnly? start, TimeOnly? end, int? capacity, bool needsReview = false) =>
			new(tripId, null, Guid.NewGuid(), Guid.NewGuid(), "Morning pickup", "Pickup", days,
				start, end, capacity, null, null, null, needsReview);
	}

	private static TransportScheduleValidator.ScheduleStop Stop(int order, string? arrival, string? departure) =>
		new(Guid.NewGuid(), order, TransportScheduleValidator.ParseTime(arrival), TransportScheduleValidator.ParseTime(departure));
}
