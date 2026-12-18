using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Route_draft_saves_independent_pickup_and_drop_endpoints()
	{
		var medium = Factory.SeededMediumId;
		var first = (await CreateStopAsync(medium, UniqueName("Pickup start"), "East")).Data!;
		var last = (await CreateStopAsync(medium, UniqueName("Drop end"), "West")).Data!;
		using var pin = await Client.PutAsJsonAsync("/api/transport/settings/school-location",
			new { placeId = "test-school-route-pin", latitude = 21.18m, longitude = 72.84m }, JsonOptions);
		pin.StatusCode.ShouldBe(HttpStatusCode.OK);
		var code = $"TR{Guid.NewGuid():N}"[..10];
		var name = UniqueName("Two Directions");
		var scope = $"?academicMediumId={medium}";
		var stopStart = new { source = "Stop", stopId = first.Id, label = "Untrusted label" };
		var stopEnd = new { source = "Stop", stopId = last.Id };
		var school = new { source = "School" };
		var map = new { source = "Map", placeId = "test-alternate-route-gate", label = "External name", latitude = 21.61m, longitude = 72.82m };
		using var invalidCreate = await Client.PostAsJsonAsync($"/api/transport/routes/drafts{scope}", new
		{
			routeName = name,
			routeCode = code,
			serviceDirection = "Pickup",
			routeEndpoints = new { pickupStart = school, pickupEnd = school }
		}, JsonOptions);
		invalidCreate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var created = await Client.PostAsJsonAsync($"/api/transport/routes/drafts{scope}", new
		{
			routeName = name,
			routeCode = code,
			serviceDirection = "Both",
			routeEndpoints = new { pickupStart = stopStart, pickupEnd = school, dropStart = map, dropEnd = stopEnd }
		}, JsonOptions);
		created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
		var draft = (await created.Content.ReadFromJsonAsync<Result<JsonElement>>(JsonOptions))!.Data;
		var routeUrl = $"/api/transport/routes/{draft.GetProperty("id").GetGuid()}";
		var route = (await GetAndReadAsync<Result<JsonElement>>($"{routeUrl}{scope}")).Data;
		var endpoints = route.GetProperty("routeEndpoints");
		endpoints.GetProperty("pickupStart").GetProperty("label").GetString().ShouldBe(first.StopName);
		endpoints.GetProperty("pickupEnd").GetProperty("source").GetString().ShouldBe("School");
		endpoints.GetProperty("pickupEnd").GetProperty("latitude").GetDecimal().ShouldBe(21.18m);
		endpoints.GetProperty("dropStart").GetProperty("placeId").GetString().ShouldBe(map.placeId);
		endpoints.GetProperty("dropStart").GetProperty("latitude").ValueKind.ShouldBe(JsonValueKind.Null);
		endpoints.GetProperty("dropStart").GetProperty("label").GetString().ShouldBe("Google Maps location");
		endpoints.GetProperty("dropEnd").GetProperty("stopId").GetGuid().ShouldBe(last.Id);
		route.GetProperty("startPoint").GetString().ShouldBe(first.StopName);
		route.GetProperty("endPoint").GetString().ShouldBe("School bus gate");

		using var invalidUpdate = await Client.PutAsJsonAsync($"{routeUrl}/draft-details{scope}", new
		{
			routeName = name,
			routeCode = code,
			serviceDirection = "Both",
			routeEndpoints = new { pickupStart = school, pickupEnd = map, dropStart = school, dropEnd = school }
		}, JsonOptions);
		invalidUpdate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		using var updated = await Client.PutAsJsonAsync($"{routeUrl}/draft-details{scope}", new
		{
			routeName = name,
			routeCode = code,
			serviceDirection = "Both",
			routeEndpoints = new { pickupStart = school, pickupEnd = map, dropStart = stopStart, dropEnd = school }
		}, JsonOptions);
		updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
		var list = await GetAndReadAsync<Result<PagedResultDto<JsonElement>>>(
			$"/api/transport/routes{scope}&search={code}&publicationStatus=Draft");
		var updatedEndpoints = list.Data!.Items.Single().GetProperty("routeEndpoints");
		updatedEndpoints.GetProperty("pickupStart").GetProperty("source").GetString().ShouldBe("School");
		updatedEndpoints.GetProperty("pickupEnd").GetProperty("source").GetString().ShouldBe("Map");
		updatedEndpoints.GetProperty("dropStart").GetProperty("stopId").GetGuid().ShouldBe(first.Id);
		updatedEndpoints.GetProperty("dropEnd").GetProperty("source").GetString().ShouldBe("School");

		using var assignment = await Client.PostAsJsonAsync($"{routeUrl}/stops{scope}",
			new { stops = new[] { new { stopId = first.Id, order = 1 }, new { stopId = last.Id, order = 2 } } }, JsonOptions);
		assignment.StatusCode.ShouldBe(HttpStatusCode.OK, await assignment.Content.ReadAsStringAsync());
		await SaveScheduleAsync("Pickup", first.Id, "07:30", "08:30");
		await SaveScheduleAsync("Drop", last.Id, "14:30", "15:30");
		using var published = await Client.PostAsync($"{routeUrl}/publish{scope}", null);
		published.StatusCode.ShouldBe(HttpStatusCode.OK, await published.Content.ReadAsStringAsync());
		var publishedRoute = (await GetAndReadAsync<Result<JsonElement>>($"{routeUrl}{scope}")).Data;
		publishedRoute.GetProperty("publicationStatus").GetString().ShouldBe("Published");
		publishedRoute.GetProperty("routeEndpoints").GetProperty("pickupEnd").GetProperty("placeId")
			.GetString().ShouldBe(map.placeId);

		async Task SaveScheduleAsync(string direction, Guid stopId, string startTime, string endTime)
		{
			using var scheduled = await Client.PostAsJsonAsync($"{routeUrl}/scheduled-trips{scope}", new
			{
				name = direction,
				direction,
				startTime,
				endTime,
				operatingDays = new[] { 1, 3, 5 },
				seatCapacity = 20,
				stops = new[] { new { stopId, order = 1 } }
			}, JsonOptions);
			scheduled.StatusCode.ShouldBe(HttpStatusCode.OK, await scheduled.Content.ReadAsStringAsync());
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Existing_route_can_save_structured_endpoints_without_changing_legacy_schedule_rules()
	{
		var medium = Factory.SeededMediumId;
		var route = (await CreateRouteAsync(medium, UniqueName("Existing Route Edit"))).Data!;
		var scope = $"?academicMediumId={medium}";
		var path = $"/api/transport/routes/{route.Id}";
		var stop = (await CreateStopAsync(medium, UniqueName("Existing Route Stop"), "East")).Data!;
		await AssignRouteStopsAsync(medium, route.Id, stop.Id);

		using var updated = await Client.PutAsJsonAsync($"{path}/draft-details{scope}", new
		{
			routeName = $"{route.RouteName} updated",
			routeCode = route.RouteCode,
			serviceDirection = "Pickup",
			routeEndpoints = new
			{
				pickupStart = new { source = "Stop", stopId = stop.Id },
				pickupEnd = new { source = "Legacy", label = route.EndPoint }
			}
		}, JsonOptions);
		updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
		var reread = (await GetAndReadAsync<Result<TransportRouteDto>>($"{path}{scope}")).Data!;
		reread.ServiceDirection.ShouldBe("Pickup");
		reread.PublicationStatus.ShouldBe("Legacy");
		reread.PickupSchedule!.StartTime.ShouldBe(route.PickupSchedule!.StartTime);
		reread.RouteEndpoints!.PickupStart!.StopId.ShouldBe(stop.Id);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Route_endpoint_write_validates_direction_scope_and_legacy_labels()
	{
		var medium = Factory.SeededMediumId;
		var another = await GetOtherMediumIdAsync(medium);
		var sharedStop = (await CreateStopAsync(another, UniqueName("Other Medium"), "East")).Data!;
		var otherYear = await CreateOtherTransportYearAsync();
		var outsideStop = (await PostAndReadAsync<Result<TransportStopDto>>($"/api/transport/stops?academicYearId={otherYear}",
			new CreateUpdateTransportStopDto { StopName = UniqueName("Other Year"), Landmark = "Gate" })).Data!;
		var code = $"TR{Guid.NewGuid():N}"[..10];
		var name = UniqueName("Legacy plan");
		var scope = $"?academicMediumId={medium}";
		var start = new { source = "Legacy", label = "Existing stop" };
		var end = new { source = "Legacy", label = "Existing school" };
		var map = new { source = "Map", placeId = "test-legacy-route-gate" };
		using var created = await Client.PostAsJsonAsync($"/api/transport/routes/drafts{scope}",
			new { routeName = name, routeCode = code, serviceDirection = "Drop", startPoint = start.label, endPoint = end.label }, JsonOptions);
		created.StatusCode.ShouldBe(HttpStatusCode.OK);
		var draft = (await created.Content.ReadFromJsonAsync<Result<JsonElement>>(JsonOptions))!.Data;
		var path = $"/api/transport/routes/{draft.GetProperty("id").GetGuid()}/draft-details{scope}";

		async Task<HttpStatusCode> SaveAsync(object routeEndpoints)
		{
			using var result = await Client.PutAsJsonAsync(path,
				new { routeName = name, routeCode = code, serviceDirection = "Drop", routeEndpoints }, JsonOptions);
			return result.StatusCode;
		}

		(await SaveAsync(new { dropStart = map })).ShouldNotBe(HttpStatusCode.OK);
		(await SaveAsync(new { dropStart = map, dropEnd = new { source = "Stop", stopId = outsideStop.Id } })).ShouldNotBe(HttpStatusCode.OK);
		(await SaveAsync(new { dropStart = map, dropEnd = new { source = "Legacy", label = "Invented" } })).ShouldNotBe(HttpStatusCode.OK);
		(await SaveAsync(new { dropStart = end, dropEnd = start })).ShouldBe(HttpStatusCode.OK);
		(await SaveAsync(new { dropStart = map, dropEnd = start })).ShouldBe(HttpStatusCode.OK);
		using var rename = await Client.PutAsJsonAsync(path,
			new { routeName = $"{name} renamed", routeCode = code }, JsonOptions);
		rename.StatusCode.ShouldBe(HttpStatusCode.OK, await rename.Content.ReadAsStringAsync());
		var renamed = (await rename.Content.ReadFromJsonAsync<Result<JsonElement>>(JsonOptions))!.Data;
		renamed.GetProperty("routeEndpoints").GetProperty("dropStart").GetProperty("placeId").GetString().ShouldBe(map.placeId);
		renamed.GetProperty("startPoint").GetString().ShouldBe(start.label);
		renamed.GetProperty("endPoint").GetString().ShouldBe("Google Maps location");
		using var legacyChange = await Client.PutAsJsonAsync(path,
			new { routeName = name, routeCode = code, startPoint = "Changed without endpoints" }, JsonOptions);
		legacyChange.IsSuccessStatusCode.ShouldBeFalse();
		(await SaveAsync(new { dropStart = map, dropEnd = new { source = "Stop", stopId = sharedStop.Id } })).ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Route_editor_can_read_gate_coordinates_with_route_permissions()
	{
		const string settings = "/api/transport/settings/school-location";
		using var saved = await Client.PutAsJsonAsync(settings,
			new { placeId = "test-narrow-route-pin", latitude = 21.22m, longitude = 72.79m }, JsonOptions);
		saved.StatusCode.ShouldBe(HttpStatusCode.OK);
		var scope = $"?academicMediumId={Factory.SeededMediumId}";
		using var viewer = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubModulePermissions.RouteManagement);
		using var denied = await viewer.GetAsync($"/api/transport/routes/school-location{scope}");
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var editor = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		editor.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			$"{ShikshaMitraSubModulePermissions.RouteManagement},{ShikshaMitraSubmodulePermissions.Transport.RouteManagement.Add}");
		using var forbidden = await editor.GetAsync(settings);
		forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var data = (await editor.GetFromJsonAsync<JsonElement>($"/api/transport/routes/school-location{scope}", JsonOptions)).GetProperty("data");
		data.EnumerateObject().Count().ShouldBe(2);
		data.GetProperty("latitude").GetDecimal().ShouldBe(21.22m);
		data.GetProperty("longitude").GetDecimal().ShouldBe(72.79m);
	}
}
