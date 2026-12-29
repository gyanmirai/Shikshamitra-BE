using System;
using System.Linq;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportDashboardPhase2Analytics_Tests
{
	[Fact]
	public void Attendance_range_uses_only_selected_days_and_never_fills_future_days()
	{
		var from = new DateOnly(2026, 12, 6);
		var result = TransportDashboardAnalytics.BuildAttendanceRange(from, from.AddDays(10), from.AddDays(8),
			[new(from.AddDays(-1), 4, 4), new(from, 3, 2), new(from.AddDays(7), 2, 1), new(from.AddDays(9), 3, 0)]);
		result.Daily.Length.ShouldBe(9);
		result.Daily.Sum(row => row.Started).ShouldBe(5);
		result.Weekly.Select(row => row.Started).ShouldBe([3, 2]);
		result.Monthly.Single().Completed.ShouldBe(3);
		TransportDashboardAnalytics.BuildAttendanceRange(from, from.AddDays(30), from.AddDays(-1), []).Daily.ShouldBeEmpty();
	}

	[Fact]
	public void Growth_uses_effective_intervals_and_filters_after_resolving_latest_assignment()
	{
		var memberId = Guid.NewGuid();
		var studentId = Guid.NewGuid();
		var routeA = Guid.NewGuid();
		var routeB = Guid.NewGuid();
		var stopId = Guid.NewGuid();
		var day = new DateOnly(2026, 12, 1);
		DateTime Timestamp(int offset) => day.AddDays(offset).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		TransportDashboardAnalytics.MembershipInterval[] intervals =
		[
			new(memberId, TransportMemberType.Student, studentId, routeA, stopId, null, Timestamp(0), Timestamp(2), Guid.NewGuid()),
			new(memberId, TransportMemberType.Student, studentId, routeB, null, stopId, Timestamp(2), Timestamp(4), Guid.NewGuid()),
			new(Guid.NewGuid(), TransportMemberType.Student, studentId, routeB, null, stopId, Timestamp(2), Timestamp(4), Guid.NewGuid()),
			new(memberId, TransportMemberType.Student, studentId, routeA, stopId, stopId, Timestamp(7), null, Guid.NewGuid())
		];
		var routeAHistory = TransportDashboardAnalytics.BuildMembershipGrowth(day, day.AddDays(5), day.AddDays(5), intervals, routeA, "Pickup");
		routeAHistory.Select(row => row.Members).ShouldBe([1, 1, 0, 0, 0, 0]);
		var routeBHistory = TransportDashboardAnalytics.BuildMembershipGrowth(day, day.AddDays(8), day.AddDays(5), intervals, routeB, "Drop");
		routeBHistory.Select(row => row.Members).ShouldBe([0, 0, 1, 1, 0, 0]);
	}

	[Fact]
	public void Direction_filter_counts_only_selected_member_services()
	{
		var routeId = Guid.NewGuid();
		var first = Guid.NewGuid();
		var next = Guid.NewGuid();
		var both = new TransportDashboardAnalytics.Allocation(Guid.NewGuid(), routeId, Guid.NewGuid(), first, next);
		var dropOnly = new TransportDashboardAnalytics.Allocation(Guid.NewGuid(), routeId, Guid.NewGuid(), null, next);
		TransportDashboardAnalytics.MatchesDirection(both, "Pickup").ShouldBeTrue();
		TransportDashboardAnalytics.MatchesDirection(dropOnly, "Pickup").ShouldBeFalse();
		var pickup = TransportDashboardAnalytics.SelectDirection(both, "Pickup");
		pickup.PickupStopId.ShouldBe(first);
		pickup.DropStopId.ShouldBeNull();
	}
}
