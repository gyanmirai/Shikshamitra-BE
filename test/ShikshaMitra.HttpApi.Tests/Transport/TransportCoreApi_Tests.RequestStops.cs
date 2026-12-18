using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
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
	public async Task Request_review_can_search_active_stops_and_find_nearby_locations_with_its_own_permission()
	{
		var scope = $"academicMediumId={Factory.SeededMediumId}";
		var stopName = UniqueName("Request stop");
		const decimal latitude = 18.536m;
		const decimal longitude = 73.853m;
		var nearest = await CreateAsync("near", latitude);
		var further = await CreateAsync("further", latitude + 0.009m);
		var outside = await CreateAsync("outside", latitude + 0.04m);
		var inactive = await CreateAsync("inactive", latitude);
		using var deactivated = await Client.PutAsJsonAsync($"/api/transport/stops/{inactive}/status?{scope}",
			new { status = TransportRecordStatus.Inactive }, JsonOptions);
		deactivated.EnsureSuccessStatusCode();

		using var reviewer = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		reviewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubModulePermissions.ApplicationManagement);
		using var management = await reviewer.GetAsync($"/api/transport/stops?{scope}");
		management.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var options = await reviewer.GetFromJsonAsync<Result<PagedResultDto<TransportRequestStopOption>>>(
			$"/api/transport/applications/stop-options?{scope}&search={Uri.EscapeDataString(stopName)}", JsonOptions);
		options!.Data!.TotalCount.ShouldBe(3);
		options.Data.Items.Select(stop => stop.Id).Order().ShouldBe(new[] { nearest, further, outside }.Order());
		options.Data.Items.Single(stop => stop.Id == nearest).ApproxKmFromSchool.ShouldBe(5.63m);

		var nearbyPath = $"/api/transport/applications/nearby-stops?{scope}&longitude=73.853";
		var nearby = await reviewer.GetFromJsonAsync<Result<List<TransportRequestNearbyStop>>>(
			nearbyPath + "&latitude=18.536", JsonOptions);
		var stops = nearby!.Data!.Where(stop => stop.StopName.StartsWith(stopName, StringComparison.Ordinal)).ToList();
		stops.Select(stop => stop.StopId).ShouldBe(new[] { nearest, further });
		stops[0].DistanceKm.ShouldBe(0);
		stops[0].ApproxKmFromSchool.ShouldBe(5.63m);
		stops[1].DistanceKm.ShouldBeInRange(0.99, 1.01);

		using var invalid = await reviewer.GetAsync(nearbyPath + "&latitude=91");
		invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var googlePlaceId = $"TestPlace-{Guid.NewGuid():N}";
		using var googleStop = await Client.PostAsJsonAsync($"/api/transport/stops?{scope}",
			new { stopName = UniqueName("Google request stop"), googlePlaceId }, JsonOptions);
		googleStop.EnsureSuccessStatusCode();
		var googleStopId = (await googleStop.Content.ReadFromJsonAsync<Result<TransportStopDto>>(JsonOptions))!.Data!.Id;
		var exact = await reviewer.GetFromJsonAsync<Result<List<TransportRequestNearbyStop>>>(
			$"/api/transport/applications/nearby-stops?{scope}&googlePlaceId={googlePlaceId}", JsonOptions);
		var match = exact!.Data!.Single();
		match.StopId.ShouldBe(googleStopId);
		match.DistanceKm.ShouldBe(0);

		async Task<Guid> CreateAsync(string suffix, decimal stopLatitude)
		{
			using var response = await Client.PostAsJsonAsync($"/api/transport/stops?{scope}", new
			{
				stopName = $"{stopName} {suffix}",
				landmark = stopName,
				approxKmFromSchool = 5.63m,
				latitude = stopLatitude,
				longitude
			}, JsonOptions);
			response.EnsureSuccessStatusCode();
			return (await response.Content.ReadFromJsonAsync<Result<TransportStopDto>>(JsonOptions))!.Data!.Id;
		}
	}
}
