using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Transport;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Academic.Mobile;

public partial class MobileAcademicAppService_Tests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Transport_stop_change_requires_a_future_school_date(bool parent) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var fixture = await Seed(tenantId, parent);
		using var identity = SignIn(fixture.User.Id);
		var transport = GetRequiredService<IMobileTransportAppService>();
		var school = await transport.GetContextAsync(fixture.Student.Id, fixture.Year.Id);
		var input = new MobileTransportRequestInput
		{
			ApplicationType = "StopChange", Service = "Pickup", ClientRequestKey = Guid.NewGuid(),
			PickupLocation = new("New stop", null, null, null, null, null)
		};
		foreach (var date in new[] { school.SchoolDate.AddDays(-1), school.SchoolDate })
		{
			input.RequestedStartDate = date;
			(await Should.ThrowAsync<BusinessException>(() => transport.CreateRequestAsync(fixture.Student.Id, fixture.Year.Id, input)))
				.Code.ShouldBe(TransportErrorCodes.ApplicationDateInvalid);
		}
		input.RequestedStartDate = school.SchoolDate.AddDays(1);
		(await Should.ThrowAsync<BusinessException>(() => transport.CreateRequestAsync(fixture.Student.Id, fixture.Year.Id, input)))
			.Code.ShouldBe(TransportErrorCodes.MemberNotFound);
	});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Transport_manual_request_is_owned_idempotent_and_preserves_separate_locations(bool parent) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var fixture = await Seed(tenantId, parent);
		using var identity = SignIn(fixture.User.Id);
		var transport = GetRequiredService<IMobileTransportAppService>();
		var school = await transport.GetContextAsync(fixture.Student.Id, fixture.Year.Id);
		var overview = await transport.GetOverviewAsync(fixture.Student.Id, fixture.Year.Id);
		overview.ServiceStatus.ShouldBe("NotEnabled");
		await Should.ThrowAsync<AbpAuthorizationException>(() => transport.GetRequestsAsync(Guid.NewGuid(), fixture.Year.Id, 1, 20));
		await Should.ThrowAsync<AbpAuthorizationException>(() => transport.GetStopsAsync(Guid.NewGuid(), fixture.Year.Id, null, 1, 20));
		await Should.ThrowAsync<AbpAuthorizationException>(() => transport.GetJourneyAsync(Guid.NewGuid(), fixture.Year.Id, school.SchoolDate));

		var input = new MobileTransportRequestInput
		{
			ApplicationType = "NewEnrollment", Service = "Both", RequestedStartDate = school.SchoolDate.AddDays(1),
			ClientRequestKey = Guid.NewGuid(), PickupLocation = new("Pickup street", "Park", null, null, null, null),
			DropLocation = new("Drop street", null, null, null, 23, 72)
		};
		var request = await transport.CreateRequestAsync(fixture.Student.Id, fixture.Year.Id, input);
		request.StatusName.ShouldBe("Pending");
		request.Source.ShouldBe(parent ? "ParentApp" : "StudentApp");
		request.RequestedPickupLocation!.Address.ShouldBe("Pickup street");
		request.RequestedDropLocation!.Address.ShouldBe("Drop street");
		request.EstimatedFeeAmount.ShouldBeNull();
		(await transport.CreateRequestAsync(fixture.Student.Id, fixture.Year.Id, input)).Id.ShouldBe(request.Id);
		input.Notes = "Changed request";
		(await Should.ThrowAsync<BusinessException>(() => transport.CreateRequestAsync(fixture.Student.Id, fixture.Year.Id, input)))
			.Code.ShouldBe(TransportErrorCodes.ApplicationDuplicate);
		input.Notes = null;
		var otherUser = new IdentityUser(Guid.NewGuid(), "other-family", "other-family@example.test", tenantId);
		otherUser.SetEmailConfirmed(true);
		await Insert(otherUser);
		await Insert(new StudentPortalAccountLink(Guid.NewGuid(), tenantId, fixture.Student.Id, otherUser.Id,
			parent ? "student" : "guardian", parent ? "self" : "mother", Guid.NewGuid()));
		using (SignIn(otherUser.Id))
		{
			(await Should.ThrowAsync<BusinessException>(() => transport.CreateRequestAsync(fixture.Student.Id, fixture.Year.Id, input)))
				.Code.ShouldBe(TransportErrorCodes.ApplicationDuplicate);
		}
		(await transport.GetRequestsAsync(fixture.Student.Id, fixture.Year.Id, 1, 20)).TotalCount.ShouldBe(1);
		(await transport.GetOverviewAsync(fixture.Student.Id, fixture.Year.Id)).ServiceStatus.ShouldBe("Pending");
		await Should.ThrowAsync<AbpAuthorizationException>(() => transport.GetRequestAsync(Guid.NewGuid(), fixture.Year.Id, request.Id));
		(await transport.WithdrawAsync(fixture.Student.Id, fixture.Year.Id, request.Id)).StatusName.ShouldBe("Cancelled");
		(await transport.WithdrawAsync(fixture.Student.Id, fixture.Year.Id, request.Id)).Id.ShouldBe(request.Id);
	});

	[Fact]
	public Task Transport_journey_reads_only_the_students_recorded_leg_and_keeps_unmarked_distinct() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var fixture = await Seed(tenantId, parent: true);
		using var identity = SignIn(fixture.User.Id);
		var transport = GetRequiredService<IMobileTransportAppService>();
		var school = await transport.GetContextAsync(fixture.Student.Id, fixture.Year.Id);
		var today = school.SchoolDate;
		var recordedDate = today.AddDays(-1);
		var medium = fixture.Student.AcademicMediumId;
		var route = new TransportRoute(Guid.NewGuid(), tenantId, medium, "Route 7", "R7", "Pickup", 5,
			null, null, "Park", "School gate", null, null, null, null);
		route.SetAcademicYear(fixture.Year.Id);
		await Insert(route);
		var stop = new TransportStop(Guid.NewGuid(), tenantId, medium, "Park", "Gate", null, null, 3, null, null, null, null);
		stop.SetAcademicYear(fixture.Year.Id);
		await Insert(stop);
		var trip = new TransportScheduledTrip(Guid.NewGuid(), tenantId, medium, route.Id, "Morning", "Pickup",
			[0, 1, 2, 3, 4, 5, 6], new TimeOnly(7, 0), new TimeOnly(8, 0), 30, null, null, null, false);
		trip.SetAcademicYear(fixture.Year.Id);
		trip.Publish(recordedDate.AddDays(-2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
		await Insert(trip);
		await Insert(new TransportScheduledTripStop(Guid.NewGuid(), tenantId, trip.Id, stop.Id, 1, new TimeOnly(7, 10), new TimeOnly(7, 11)));
		var later = new TransportScheduledTrip(Guid.NewGuid(), tenantId, medium, route.Id, "Later morning", "Pickup",
			[0, 1, 2, 3, 4, 5, 6], new TimeOnly(8, 0), new TimeOnly(9, 0), 30, null, null, null, false);
		later.SetAcademicYear(fixture.Year.Id);
		later.Publish(recordedDate.AddDays(-2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
		await Insert(later);
		await Insert(new TransportScheduledTripStop(Guid.NewGuid(), tenantId, later.Id, stop.Id, 1, new TimeOnly(8, 10), new TimeOnly(8, 11)));
		var member = new TransportMember(Guid.NewGuid(), tenantId, medium, TransportMemberType.Student, fixture.Student.Id, null,
			"Student", null, null, null, null, null, null, null);
		member.SetAcademicYear(fixture.Year.Id);
		await Insert(member);
		var assignment = new TransportMemberRouteAssignment(Guid.NewGuid(), tenantId, medium, member.Id, route.Id, stop.Id, null,
			recordedDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), null, null);
		assignment.SetAcademicYear(fixture.Year.Id);
		assignment.RecordServiceStops(stop.Id, null, null);
		await Insert(assignment);
		var reviewedLink = new TransportLegacyTripLink(Guid.NewGuid(), tenantId, medium, assignment.Id, trip.Id, "Pickup", reviewed: true);
		reviewedLink.SetAcademicYear(fixture.Year.Id);
		await Insert(reviewedLink);
		var schoolGate = Guid.Empty;
		var boardedAt = new DateTimeOffset(recordedDate.ToDateTime(new TimeOnly(7, 13), DateTimeKind.Utc));
		var droppedAt = boardedAt.AddMinutes(48);
		var run = new TransportAttendanceRun(Guid.NewGuid(), tenantId, fixture.Year.Id, trip, recordedDate, "Route 7 (historical)",
			"BUS-7", [new(stop.Id, "Park (historical)", new(7, 10), true), new(schoolGate, "School gate", new(8, 0), false)],
			[new(member.Id, "Student", null, null, stop.Id, schoolGate), new(Guid.NewGuid(), "Another rider", null, null, stop.Id, schoolGate)],
			fixture.User.Id, boardedAt.AddMinutes(-5));
		run.Mark(member.Id, stop.Id, TransportAttendanceActions.Board, null, fixture.User.Id, boardedAt);
		run.Mark(member.Id, schoolGate, TransportAttendanceActions.DropOff, null, fixture.User.Id, droppedAt);
		await Insert(run);
		var day = await transport.GetJourneyAsync(fixture.Student.Id, fixture.Year.Id, recordedDate);
		var leg = day.Legs.Single();
		leg.RouteName.ShouldBe("Route 7 (historical)");
		leg.BoardingStop.ShouldBe("Park (historical)");
		leg.BoardedAt.ShouldBe(boardedAt);
		leg.DroppedAt.ShouldBe(droppedAt);
		leg.Status.ShouldBe("DroppedOff");
		var scheduled = (await transport.GetJourneyAsync(fixture.Student.Id, fixture.Year.Id, today)).Legs.Single();
		scheduled.Status.ShouldBe("Scheduled");
		scheduled.TripName.ShouldBe("Morning");
		var calendar = await transport.GetCalendarAsync(fixture.Student.Id, fixture.Year.Id, recordedDate.ToString("yyyy-MM"));
		var recorded = calendar.Days.Single(row => row.Date == recordedDate);
		recorded.PickupStatus.ShouldBe("DroppedOff");
		recorded.DropStatus.ShouldBe("NoService");
	});
}
