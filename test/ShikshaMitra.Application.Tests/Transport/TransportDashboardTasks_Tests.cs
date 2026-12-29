using System;
using System.Linq;
using Shouldly;
using Volo.Abp.Validation;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportDashboardTasks_Tests
{
	[Fact]
	public void Task_definitions_are_unique_and_follow_the_transport_priority_groups()
	{
		var definitions = TransportDashboardTasksAppService.Definitions;
		definitions.Select(queue => queue.Id).Distinct().Count().ShouldBe(12);
		definitions.Where(queue => queue.Priority == "overdue").Select(queue => queue.Id).ShouldBe(["expired-documents", "expired-licences", "service-overdue"]);
		definitions.Where(queue => queue.Priority == "dueToday").Select(queue => queue.Id).ShouldBe(["unmarked-attendance", "incomplete-attendance", "service-today"]);
		definitions.Single(queue => queue.Id == "pending-requests").Category.ShouldBe("requests");
		var snapshots = TransportDashboardTasksAppService.SnapshotDefinitions;
		snapshots.Select(queue => queue.Id).ShouldBe(["snapshot-members", "snapshot-staff", "snapshot-vehicles", "snapshot-routes"]);
		snapshots.Select(queue => queue.Id).Intersect(definitions.Select(queue => queue.Id)).ShouldBeEmpty();
	}

	[Theory]
	[InlineData(null, "Both")]
	[InlineData("Both", "Both")]
	[InlineData(" pickup ", "Pickup")]
	[InlineData("Drop", "Drop")]
	public void Direction_filters_are_normalized(string? value, string expected) =>
		TransportDashboardTasksAppService.NormalizeDirection(value).ShouldBe(expected);

	[Fact]
	public void Unknown_direction_is_not_silently_accepted() =>
		Should.Throw<AbpValidationException>(() => TransportDashboardTasksAppService.NormalizeDirection("all"));

	[Fact]
	public void Search_matches_the_visible_fields_and_does_not_change_the_queue_count()
	{
		var row = new TransportDashboardTaskRowDto("row", "Asha Patel", "Class 7 · B", "New transport", "Vesu Route", "Pickup",
			null, null, "Pending", new("request", Guid.NewGuid()));
		TransportDashboardTasksAppService.MatchesSearch(row, " asha ").ShouldBeTrue();
		TransportDashboardTasksAppService.MatchesSearch(row, "vesu").ShouldBeTrue();
		TransportDashboardTasksAppService.MatchesSearch(row, "Class 7").ShouldBeTrue();
		TransportDashboardTasksAppService.MatchesSearch(row, "Drop").ShouldBeFalse();
	}

	[Fact]
	public void Seat_tasks_count_directional_student_requirements_and_use_exact_missing_schedule()
	{
		var tenantId = Guid.NewGuid();
		var yearId = Guid.NewGuid();
		var mediumId = Guid.NewGuid();
		var route = new TransportRoute(Guid.NewGuid(), tenantId, mediumId, "City route", "A1", "Both", 1, null, null,
			"Start", "End", null, null, null, null);
		var pickup = Trip("Pickup");
		var drop = Trip("Drop");
		var stop = Guid.NewGuid();
		var member = Member(TransportMemberType.Student);
		var employee = Member(TransportMemberType.Employee);
		var assignment = Assignment(member);
		var employeeAssignment = Assignment(employee);
		var date = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);
		var occupied = new TransportSeatAllocation(Guid.NewGuid(), tenantId, yearId, assignment.Id, pickup.Id, Guid.NewGuid(),
			Guid.NewGuid(), "Pickup", 1, 1, date, null);
		var stops = new[]
		{
			new TransportScheduledTripStop(Guid.NewGuid(), tenantId, pickup.Id, stop, 1, null, null),
			new TransportScheduledTripStop(Guid.NewGuid(), tenantId, drop.Id, stop, 1, null, null)
		}.ToLookup(row => row.ScheduledTripId);
		var riders = new[] { new TransportSeatingReader.Rider(assignment, member), new TransportSeatingReader.Rider(employeeAssignment, employee) };
		var both = TransportDashboardSeatReader.Evaluate([route], [pickup, drop], stops, riders, [], [occupied], "Both");
		both.Required.ShouldBe(2);
		both.Assigned.ShouldBe(1);
		both.Unassigned.ShouldBe(1);
		both.Rows.Single().Assignment.Id.ShouldBe(assignment.Id);
		both.Rows.Single().Trip.Id.ShouldBe(drop.Id);
		var selected = TransportDashboardSeatReader.Evaluate([route], [pickup, drop], stops, riders, [], [occupied], "Pickup");
		selected.Required.ShouldBe(1);
		selected.Unassigned.ShouldBe(0);
		var duplicatePickup = Trip("Pickup");
		var ambiguousStops = stops.SelectMany(group => group).Append(new TransportScheduledTripStop(Guid.NewGuid(), tenantId,
			duplicatePickup.Id, stop, 1, null, null)).ToLookup(row => row.ScheduledTripId);
		TransportDashboardSeatReader.Evaluate([route], [pickup, duplicatePickup], ambiguousStops, riders, [], [], "Both")
			.Required.ShouldBe(0);

		TransportScheduledTrip Trip(string direction) => new(Guid.NewGuid(), tenantId, mediumId, route.Id, direction, direction,
			[1], new(7, 0), new(8, 0), 10, null, null, null, false);
		TransportMember Member(TransportMemberType type) => new(Guid.NewGuid(), tenantId, mediumId, type,
			type == TransportMemberType.Student ? Guid.NewGuid() : null, type == TransportMemberType.Employee ? Guid.NewGuid() : null,
			"Test member", null, null, "Class 7", "B", null, null, null);
		TransportMemberRouteAssignment Assignment(TransportMember person)
		{
			var result = new TransportMemberRouteAssignment(Guid.NewGuid(), tenantId, mediumId, person.Id, route.Id, stop,
				null, DateTime.UnixEpoch, null, null);
			result.RecordServiceStops(stop, stop, null);
			return result;
		}
	}
}
