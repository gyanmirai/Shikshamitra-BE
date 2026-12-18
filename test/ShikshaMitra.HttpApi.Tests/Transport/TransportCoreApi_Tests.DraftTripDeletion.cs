using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Pickup_And_Drop_Route_Should_Publish_Exactly_One_Schedule_Per_Direction_With_Optional_Arrival()
	{
		var (route, scope, _, stopId) = await CreateDraftTripForDeletionAsync();
		using var details = await Client.PutAsJsonAsync($"{route}/draft-details{scope}", new
		{
			routeName = "Pickup and drop",
			routeCode = $"TR{Guid.NewGuid():N}"[..10],
			serviceDirection = "Both"
		}, JsonOptions);
		details.StatusCode.ShouldBe(HttpStatusCode.OK, await details.Content.ReadAsStringAsync());
		var saved = await GetAndReadAsync<Result<TransportRouteDto>>($"{route}{scope}");
		saved.Data!.ServiceDirection.ShouldBe("Both");

		using var missingDrop = await Client.PostAsync($"{route}/publish{scope}", null);
		missingDrop.IsSuccessStatusCode.ShouldBeFalse();

		var schedule = new SaveTransportScheduledTripDto
		{
			Name = "Afternoon schedule",
			Direction = "Pickup",
			StartTime = "14:30",
			EndTime = "15:10",
			OperatingDays = [1, 2, 3, 4, 5, 6],
			SeatCapacity = 20,
			Stops = [new TransportScheduledTripStopDto(stopId, 1, null, null)]
		};
		using var duplicatePickup = await Client.PostAsJsonAsync($"{route}/scheduled-trips{scope}", schedule, JsonOptions);
		duplicatePickup.IsSuccessStatusCode.ShouldBeFalse();

		schedule.Direction = "Drop";
		using var drop = await Client.PostAsJsonAsync($"{route}/scheduled-trips{scope}", schedule, JsonOptions);
		drop.StatusCode.ShouldBe(HttpStatusCode.OK, await drop.Content.ReadAsStringAsync());
		using var publish = await Client.PostAsync($"{route}/publish{scope}", null);
		publish.StatusCode.ShouldBe(HttpStatusCode.OK, await publish.Content.ReadAsStringAsync());
		var plan = await GetAndReadAsync<Result<TransportRoutePlanningDto>>($"{route}/planning{scope}");
		plan.Data!.ScheduledTrips.Count.ShouldBe(2);
		plan.Data.ScheduledTrips.ShouldContain(trip => trip.Direction == "Drop" && trip.PublishedAt.HasValue
			&& trip.Stops[0].ArrivalTime == null);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Delete_Draft_Trip_Should_Require_Edit_Permission_And_Same_Route_And_Handle_Retry()
	{
		var (route, scope, trip, stopId) = await CreateDraftTripForDeletionAsync();
		var tripUrl = $"{route}/scheduled-trips/{trip.Id}{scope}";
		using var reader = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		reader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubModulePermissions.RouteManagement);

		using var unauthorized = await reader.DeleteAsync(tripUrl);
		unauthorized.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var otherRoute = await CreatePlanningDraftForDeletionAsync(scope);
		using var wrongRoute = await Client.DeleteAsync($"{otherRoute}/scheduled-trips/{trip.Id}{scope}");
		wrongRoute.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		var anotherYearId = await CreateOtherTransportYearAsync();
		using var wrongYear = await Client.DeleteAsync($"{route}/scheduled-trips/{trip.Id}?academicYearId={anotherYearId}");
		wrongYear.StatusCode.ShouldBe(HttpStatusCode.NotFound);

		using var editor = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		editor.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			$"{ShikshaMitraSubModulePermissions.RouteManagement},{ShikshaMitraSubmodulePermissions.Transport.RouteManagement.Add}");
		using var deleted = await editor.DeleteAsync(tripUrl);
		deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync());
		using var repeated = await editor.DeleteAsync(tripUrl);
		repeated.StatusCode.ShouldBe(HttpStatusCode.NoContent, await repeated.Content.ReadAsStringAsync());
		using var repeatedWrongRoute = await editor.DeleteAsync($"{otherRoute}/scheduled-trips/{trip.Id}{scope}");
		repeatedWrongRoute.StatusCode.ShouldBe(HttpStatusCode.NotFound);

		var planning = await GetAndReadAsync<Result<TransportRoutePlanningDto>>($"{route}/planning{scope}");
		planning.Data!.ScheduledTrips.ShouldBeEmpty();
		var routeStops = await GetAndReadAsync<Result<TransportRouteDto>>($"{route}{scope}");
		routeStops.Data!.StopData.ShouldContain(stop => stop.StopId == stopId);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Delete_Draft_Trip_Should_Preserve_Published_And_Unpublished_Trips_On_Published_Routes()
	{
		var (route, scope, trip, _) = await CreateDraftTripForDeletionAsync();
		using var draft = await Client.PostAsJsonAsync($"{route}/scheduled-trips{scope}",
			new SaveTransportScheduledTripDto { Name = "Later draft", Direction = "Drop" }, JsonOptions);
		draft.StatusCode.ShouldBe(HttpStatusCode.OK, await draft.Content.ReadAsStringAsync());
		var unpublishedTrip = (await draft.Content.ReadFromJsonAsync<Result<TransportScheduledTripDto>>(JsonOptions))!.Data!;
		using var published = await Client.PostAsync($"{route}/publish{scope}", null);
		published.StatusCode.ShouldBe(HttpStatusCode.OK, await published.Content.ReadAsStringAsync());

		foreach (var tripId in new[] { trip.Id, unpublishedTrip.Id })
		{
			using var delete = await Client.DeleteAsync($"{route}/scheduled-trips/{tripId}{scope}");
			delete.IsSuccessStatusCode.ShouldBeFalse();
			(await delete.Content.ReadAsStringAsync()).ShouldContain(TransportErrorCodes.RouteScheduleInvalid);
		}

		var planning = await GetAndReadAsync<Result<TransportRoutePlanningDto>>($"{route}/planning{scope}");
		planning.Data!.ScheduledTrips.ShouldContain(item => item.Id == trip.Id && item.PublishedAt.HasValue);
		planning.Data!.ScheduledTrips.ShouldContain(item => item.Id == unpublishedTrip.Id && !item.PublishedAt.HasValue);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Delete_Draft_Trip_Should_Preserve_A_Linked_Rider_Assignment()
	{
		var (route, scope, trip, stopId) = await CreateDraftTripForDeletionAsync();
		var routeId = Guid.Parse(route.Split('/')[^1]);
		var mediumId = Factory.SeededMediumId;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var assignmentId = Guid.NewGuid();
		using (var testScope = Factory.Services.CreateScope())
		using (testScope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
		using (var unit = testScope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var assignments = testScope.ServiceProvider.GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>();
			var links = testScope.ServiceProvider.GetRequiredService<IRepository<TransportLegacyTripLink, Guid>>();
			var assignment = new TransportMemberRouteAssignment(assignmentId, tenantId, mediumId, Guid.NewGuid(),
				routeId, stopId, null, DateTime.UtcNow.Date, 250m, "Scope fixture");
			assignment.SetAcademicYear(Factory.SeededAcademicYearId);
			await assignments.InsertAsync(assignment);
			var link = new TransportLegacyTripLink(Guid.NewGuid(), tenantId, mediumId, assignmentId, trip.Id, "Pickup");
			link.SetAcademicYear(Factory.SeededAcademicYearId);
			await links.InsertAsync(link);
			await unit.CompleteAsync();
		}

		using var refused = await Client.DeleteAsync($"{route}/scheduled-trips/{trip.Id}{scope}");
		refused.IsSuccessStatusCode.ShouldBeFalse();
		var body = await refused.Content.ReadAsStringAsync();
		body.ShouldContain(TransportErrorCodes.RouteScheduleInvalid);
		var planning = await GetAndReadAsync<Result<TransportRoutePlanningDto>>($"{route}/planning{scope}");
		planning.Data!.ScheduledTrips.ShouldContain(item => item.Id == trip.Id);
	}

	private async Task<(string Route, string Scope, TransportScheduledTripDto Trip, Guid StopId)> CreateDraftTripForDeletionAsync()
	{
		var mediumId = Factory.SeededMediumId;
		var scope = $"?academicMediumId={mediumId}";
		var route = await CreatePlanningDraftForDeletionAsync(scope);
		var stop = (await CreateStopAsync(mediumId, UniqueName("Draft Trip Stop"), "North")).Data!;
		using var assignedStops = await Client.PostAsJsonAsync($"{route}/stops{scope}",
			new { stops = new[] { new { stopId = stop.Id, order = 1 } } }, JsonOptions);
		assignedStops.StatusCode.ShouldBe(HttpStatusCode.OK, await assignedStops.Content.ReadAsStringAsync());
		using var createdTrip = await Client.PostAsJsonAsync($"{route}/scheduled-trips{scope}", new SaveTransportScheduledTripDto
		{
			Name = "Morning pickup draft",
			Direction = "Pickup",
			StartTime = "07:30",
			EndTime = "08:30",
			OperatingDays = [1, 3],
			SeatCapacity = 20,
			Stops = [new TransportScheduledTripStopDto(stop.Id, 1, "07:45", null)]
		}, JsonOptions);
		createdTrip.StatusCode.ShouldBe(HttpStatusCode.OK, await createdTrip.Content.ReadAsStringAsync());
		var trip = (await createdTrip.Content.ReadFromJsonAsync<Result<TransportScheduledTripDto>>(JsonOptions))!.Data!;
		return (route, scope, trip, stop.Id);
	}

	private async Task<string> CreatePlanningDraftForDeletionAsync(string scope)
	{
		using var draft = await Client.PostAsJsonAsync($"/api/transport/routes/drafts{scope}", new TransportRouteDraftDto
		{
			RouteName = UniqueName("Draft trip deletion"),
			RouteCode = $"TR{Guid.NewGuid():N}"[..10],
			StartPoint = "School gate",
			EndPoint = "North Gate"
		}, JsonOptions);
		draft.StatusCode.ShouldBe(HttpStatusCode.OK, await draft.Content.ReadAsStringAsync());
		var route = (await draft.Content.ReadFromJsonAsync<Result<TransportRouteDto>>(JsonOptions))!.Data!;
		return $"/api/transport/routes/{route.Id}";
	}
}
