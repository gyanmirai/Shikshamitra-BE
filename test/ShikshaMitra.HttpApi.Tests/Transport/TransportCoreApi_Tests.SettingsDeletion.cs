using System;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	private async Task AssertSettingsDeletionBlockedAsync(string kind, Guid id, Guid mediumId)
	{
		var result = (await GetAndReadAsync<Result<JsonElement>>($"/api/transport/settings/deletion-review/{kind}/{id}?academicMediumId={mediumId}")).Data;
		result.GetProperty("canDelete").GetBoolean().ShouldBeFalse();
		var reason = result.GetProperty("blockedReason").GetString();
		reason.ShouldNotBeNullOrWhiteSpace();
		reason!.StartsWith("TR:", StringComparison.Ordinal).ShouldBeFalse();
	}

	[Theory]
	[InlineData("vehicle-type", "vehicle-types", ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.View)]
	[InlineData("fuel-type", "fuel-types", ShikshaMitraSubmodulePermissions.Transport.Settings_FuelType.View)]
	[InlineData("servicing-type", "servicing-types", ShikshaMitraSubmodulePermissions.Transport.Settings_ServicingType.View)]
	[InlineData("vehicle-document", "required-vehicle-documents", ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleDocument.View)]
	[InlineData("zone-area", "zones-areas", ShikshaMitraSubmodulePermissions.Transport.Settings_ZoneAreaConfiguration.View)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Settings_deletion_review_requires_delete_permission_and_unused_setting_can_be_deleted(string kind, string path, string viewPermission)
	{
		var query = $"academicYearId={Factory.SeededAcademicYearId}";
		var name = UniqueName("Deletion review");
		var created = (await PostAndReadAsync<Result<JsonElement>>($"/api/transport/{path}?{query}",
			new { name, maxSizeMb = 5, acceptedFormats = new[] { 1 }, isActive = false })).Data;
		var id = created.GetProperty("id").GetGuid();
		var reviewPath = $"/api/transport/settings/deletion-review/{kind}/{id}?{query}";
		using var reader = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		reader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, viewPermission);
		(await reader.GetAsync(reviewPath)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var review = (await GetAndReadAsync<Result<JsonElement>>(reviewPath)).Data;
		review.GetProperty("canDelete").GetBoolean().ShouldBeTrue();
		var stamp = review.GetProperty("target").GetProperty("concurrencyStamp").GetString();
		stamp.ShouldNotBeNullOrWhiteSpace();
		var deletePath = $"/api/transport/{path}/{id}?{query}";
		(await Client.DeleteAsync($"{deletePath}&concurrencyStamp=stale")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await Client.DeleteAsync($"{deletePath}&concurrencyStamp={stamp}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
		(await Client.GetAsync(reviewPath)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		if (kind == "zone-area")
		{
			var staleSelection = await Client.PostAsJsonAsync($"/api/transport/stops?{query}",
				new CreateUpdateTransportStopDto { StopName = UniqueName("Stale zone stop"), Landmark = "Main Road", ZoneId = name, ApproxKmFromSchool = 3 }, JsonOptions);
			staleSelection.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			(await staleSelection.Content.ReadAsStringAsync()).ShouldContain(TransportErrorCodes.ZoneAreaUnavailable);
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Zone_deletion_rechecks_linked_stops_after_review_and_preserves_renamed_zone()
	{
		var name = UniqueName("Linked zone");
		var yearId = Factory.SeededAcademicYearId;
		var query = $"academicYearId={yearId}";
		var zone = (await PostAndReadAsync<Result<TransportZoneAreaDto>>($"/api/transport/zones-areas?{query}", new { name })).Data!;
		var reviewPath = $"/api/transport/settings/deletion-review/zone-area/{zone.Id}?{query}";
		var review = (await GetAndReadAsync<Result<JsonElement>>(reviewPath)).Data;
		review.GetProperty("canDelete").GetBoolean().ShouldBeTrue();
		var stamp = review.GetProperty("target").GetProperty("concurrencyStamp").GetString();
		await CreateStopAsync(Factory.SeededMediumId, UniqueName("Linked stop"), name.ToLowerInvariant());
		var deletePath = $"/api/transport/zones-areas/{zone.Id}?{query}";
		var delete = await Client.DeleteAsync($"{deletePath}&concurrencyStamp={stamp}");
		delete.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await delete.Content.ReadAsStringAsync()).ShouldContain("TR:Setting:030014");
		(await Client.PutAsJsonAsync(deletePath, new { name = $"{name} renamed", isActive = false }, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);
		var blocked = (await GetAndReadAsync<Result<JsonElement>>(reviewPath)).Data;
		blocked.GetProperty("canDelete").GetBoolean().ShouldBeFalse();
		blocked.GetProperty("blockedReason").GetString().ShouldNotBeNullOrWhiteSpace();
		blocked.GetProperty("blockedReason").GetString()!.StartsWith("TR:", StringComparison.Ordinal).ShouldBeFalse();
		(await Client.DeleteAsync(deletePath)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
	}
}
