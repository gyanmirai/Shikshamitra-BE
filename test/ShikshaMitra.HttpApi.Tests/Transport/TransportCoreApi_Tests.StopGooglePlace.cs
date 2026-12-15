using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Stops_Should_Persist_Place_Id_And_Keep_Manual_Fields_Independent()
	{
		const string stopsPath = "/api/transport/stops";
		const string placeId = "ChIJexample_Stop-123";
		var scope = $"?academicMediumId={Factory.SeededMediumId}";
		var stopName = UniqueName("School Pickup");
		var listPath = $"{stopsPath}{scope}&search={System.Uri.EscapeDataString(stopName)}";

		using var created = await Client.PostAsJsonAsync(stopsPath + scope,
			new { stopName, googlePlaceId = placeId }, JsonOptions);
		created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
		var data = (await created.Content.ReadFromJsonAsync<Result<JsonElement>>(JsonOptions))!.Data;
		data.GetProperty("googlePlaceId").GetString().ShouldBe(placeId);
		data.GetProperty("stopName").GetString().ShouldBe(stopName);
		data.GetProperty("landmark").GetString().ShouldBeEmpty();
		data.GetProperty("latitude").ValueKind.ShouldBe(JsonValueKind.Null);
		data.GetProperty("longitude").ValueKind.ShouldBe(JsonValueKind.Null);
		data.GetProperty("addressLine1").ValueKind.ShouldBe(JsonValueKind.Null);

		var id = data.GetProperty("id").GetGuid();
		var stopPath = $"{stopsPath}/{id}{scope}";
		using var legacyUpdate = await Client.PutAsJsonAsync(stopPath,
			new { stopName, landmark = "School sign", latitude = 21.17m, longitude = 72.83m }, JsonOptions);
		legacyUpdate.StatusCode.ShouldBe(HttpStatusCode.OK, await legacyUpdate.Content.ReadAsStringAsync());
		var list = await GetAndReadAsync<Result<PagedResultDto<JsonElement>>>(listPath);
		var saved = list.Data!.Items.Single(item => item.GetProperty("id").GetGuid() == id);
		saved.GetProperty("googlePlaceId").GetString().ShouldBe(placeId);
		saved.GetProperty("latitude").GetDecimal().ShouldBe(21.17m);
		saved.GetProperty("longitude").GetDecimal().ShouldBe(72.83m);
		saved.GetProperty("landmark").GetString().ShouldBe("School sign");

		using var missingLandmark = await Client.PutAsJsonAsync(stopPath,
			new { stopName, googlePlaceId = (string?)null }, JsonOptions);
		missingLandmark.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		using var cleared = await Client.PutAsJsonAsync(stopPath,
			new { stopName, landmark = "School sign", googlePlaceId = (string?)null }, JsonOptions);
		cleared.StatusCode.ShouldBe(HttpStatusCode.OK, await cleared.Content.ReadAsStringAsync());
		var updated = (await cleared.Content.ReadFromJsonAsync<Result<JsonElement>>(JsonOptions))!.Data;
		updated.GetProperty("googlePlaceId").ValueKind.ShouldBe(JsonValueKind.Null);
		updated.GetProperty("latitude").GetDecimal().ShouldBe(21.17m);
		updated.GetProperty("longitude").GetDecimal().ShouldBe(72.83m);

		var afterClear = await GetAndReadAsync<Result<PagedResultDto<JsonElement>>>(listPath);
		afterClear.Data!.Items.Single(item => item.GetProperty("id").GetGuid() == id)
			.GetProperty("googlePlaceId").ValueKind.ShouldBe(JsonValueKind.Null);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Stops_Should_Reject_An_Invalid_Place_Id()
	{
		using var response = await Client.PostAsJsonAsync($"/api/transport/stops?academicMediumId={Factory.SeededMediumId}",
			new { stopName = UniqueName("Place ID validation"), landmark = "School sign", googlePlaceId = "invalid\nplace" }, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}
}
