using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Charges;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.Transport;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Transport)]
public partial class TransportCoreApi_Tests : ShikshaMitraApiTestBase
{
	private static readonly byte[] MinimalPdfBytes = Encoding.UTF8.GetBytes("%PDF-1.4\n1 0 obj\n<<>>\nendobj\ntrailer\n<<>>\n%%EOF");
	private static readonly byte[] MinimalPngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAFgwJ/lN8mxQAAAABJRU5ErkJggg==");

	public TransportCoreApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Stop_editor_can_read_only_the_saved_gate_with_its_own_permission()
	{
		const string settings = "/api/transport/settings/school-location";
		var url = $"/api/transport/stops/school-origin?academicMediumId={Factory.SeededMediumId}";
		var pin = new { placeId = "synthetic-school-origin", latitude = 21.17m, longitude = 72.83m };
		using var saved = await Client.PutAsJsonAsync(settings, pin, JsonOptions);
		saved.StatusCode.ShouldBe(HttpStatusCode.OK);

		using var editor = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		editor.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, ShikshaMitraSubModulePermissions.StopManagement);
		using var forbidden = await editor.GetAsync(settings);
		forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var origin = (await editor.GetFromJsonAsync<JsonElement>(url, JsonOptions)).GetProperty("data");
		origin.GetProperty("latitude").GetDecimal().ShouldBe(pin.latitude);
		origin.GetProperty("longitude").GetDecimal().ShouldBe(pin.longitude);
		origin.EnumerateObject().Count().ShouldBe(2);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Stops_Should_Create_List_Update_Status_And_Share_Within_Academic_Year()
	{
		var mediumId = Factory.SeededMediumId;
		var otherMediumId = await GetOtherMediumIdAsync(mediumId);
		var stopName = UniqueName("North Gate");

		var created = await CreateStopAsync(mediumId, stopName, "North");
		created.Data.ShouldNotBeNull();
		created.Data!.Status.ShouldBe(TransportRecordStatus.Active);

		var list = await GetAndReadAsync<Result<PagedResultDto<TransportStopDto>>>(
			$"/api/transport/stops?academicYearId={Factory.SeededAcademicYearId}&pageNumber=1&pageSize=10&search={Uri.EscapeDataString(stopName)}");

		list.Data.ShouldNotBeNull();
		list.Data!.Items.Count(item => item.Id == created.Data.Id).ShouldBe(1);

		var sharedList = await GetAndReadAsync<Result<PagedResultDto<TransportStopDto>>>(
			$"/api/transport/stops?academicMediumId={otherMediumId}&pageNumber=1&pageSize=10&search={Uri.EscapeDataString(stopName)}");

		sharedList.Data.ShouldNotBeNull();
		sharedList.Data!.Items.ShouldContain(item => item.Id == created.Data.Id);
		created.Data.AcademicYearId.ShouldBe(Factory.SeededAcademicYearId);
		var otherYearId = await CreateOtherTransportYearAsync();
		var isolatedList = await GetAndReadAsync<Result<PagedResultDto<TransportStopDto>>>(
			$"/api/transport/stops?academicYearId={otherYearId}&pageNumber=1&pageSize=10&search={Uri.EscapeDataString(stopName)}");
		isolatedList.Data!.Items.ShouldNotContain(item => item.Id == created.Data.Id);

		var statusResponse = await Client.PutAsJsonAsync(
			$"/api/transport/stops/{created.Data.Id}/status?academicMediumId={mediumId}",
			new ChangeTransportStatusDto { Status = TransportRecordStatus.Inactive, Remarks = "Closed for repair" },
			JsonOptions);

		statusResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var statusBody = await statusResponse.Content.ReadFromJsonAsync<Result<TransportStopDto>>(JsonOptions);
		statusBody.ShouldNotBeNull();
		statusBody!.Data.ShouldNotBeNull();
		statusBody.Data!.Status.ShouldBe(TransportRecordStatus.Inactive);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Routes_Should_Create_Assign_Stops_And_Update_Status()
	{
		var mediumId = Factory.SeededMediumId;
		var firstStop = (await CreateStopAsync(mediumId, UniqueName("Pickup One"), "East")).Data!;
		var secondStop = (await CreateStopAsync(mediumId, UniqueName("Pickup Two"), "East")).Data!;
		var routeName = UniqueName("Morning Route");
		var routeCode = $"TR{Guid.NewGuid():N}"[..10].ToUpperInvariant();

		var routeCreateResponse = await Client.PostAsJsonAsync(
			$"/api/transport/routes?academicMediumId={mediumId}",
			new CreateUpdateTransportRouteDto
			{
				RouteName = routeName,
				RouteCode = routeCode,
				RouteType = "pickup",
				Distance = 12.5m,
				StartPoint = "Campus",
				EndPoint = "North Gate",
				PickupSchedule = new TransportScheduleDto
				{
					StartTime = DateTimeOffset.UtcNow.Date.AddHours(7),
					EndTime = DateTimeOffset.UtcNow.Date.AddHours(8)
				}
			},
			JsonOptions);

		routeCreateResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var routeBody = await routeCreateResponse.Content.ReadFromJsonAsync<Result<TransportRouteDto>>(JsonOptions);
		routeBody.ShouldNotBeNull();
		routeBody!.Data.ShouldNotBeNull();
		routeBody.Data!.RouteCode.ShouldBe(routeCode);

		var assignResponse = await Client.PostAsJsonAsync(
			$"/api/transport/routes/{routeBody.Data.Id}/stops?academicMediumId={mediumId}",
			new AssignTransportRouteStopsDto
			{
				Stops =
				{
					new TransportRouteStopInputDto
					{
						StopId = firstStop.Id,
						Order = 1,
						ExpectedArrivalTime = DateTimeOffset.UtcNow.Date.AddHours(7).AddMinutes(10),
						ExpectedDepartureTime = DateTimeOffset.UtcNow.Date.AddHours(7).AddMinutes(15)
					},
					new TransportRouteStopInputDto
					{
						StopId = secondStop.Id,
						Order = 2,
						ExpectedArrivalTime = DateTimeOffset.UtcNow.Date.AddHours(7).AddMinutes(25),
						ExpectedDepartureTime = DateTimeOffset.UtcNow.Date.AddHours(7).AddMinutes(30)
					}
				}
			},
			JsonOptions);

		assignResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var assigned = await assignResponse.Content.ReadFromJsonAsync<Result<System.Collections.Generic.List<TransportRouteStopDto>>>(JsonOptions);
		assigned.ShouldNotBeNull();
		assigned!.Data.ShouldNotBeNull();
		assigned.Data!.Count.ShouldBe(2);
		assigned.Data.Select(stop => stop.Order).ShouldBe(new[] { 1, 2 });

		var detail = await GetAndReadAsync<Result<TransportRouteDto>>(
			$"/api/transport/routes/{routeBody.Data.Id}?academicMediumId={mediumId}");

		detail.Data.ShouldNotBeNull();
		detail.Data!.Stops.ShouldBe(2);
		detail.Data.StopData.Count.ShouldBe(2);

		var statusResponse = await Client.PutAsJsonAsync(
			$"/api/transport/routes/{routeBody.Data.Id}/status?academicMediumId={mediumId}",
			new ChangeTransportStatusDto { Status = TransportRecordStatus.Inactive, Remarks = "Season ended" },
			JsonOptions);

		statusResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var statusBody = await statusResponse.Content.ReadFromJsonAsync<Result<TransportRouteDto>>(JsonOptions);
		statusBody.ShouldNotBeNull();
		statusBody!.Data.ShouldNotBeNull();
		statusBody.Data!.Status.ShouldBe(TransportRecordStatus.Inactive);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Route_Planning_Should_Publish_A_Complete_Trip_Without_Changing_Fares()
	{
		var mediumId = Factory.SeededMediumId;
		var stop = (await CreateStopAsync(mediumId, UniqueName("Planning Stop"), "East")).Data!;
		var alternateStop = (await CreateStopAsync(mediumId, UniqueName("Alternate Planning Stop"), "East")).Data!;
		using var clearAmount = await Client.PutAsJsonAsync(
			$"/api/transport/stops/{stop.Id}?academicMediumId={mediumId}",
			new { stopName = stop.StopName, landmark = stop.Landmark, amount = (decimal?)null },
			JsonOptions);
		clearAmount.StatusCode.ShouldBe(HttpStatusCode.OK);
		var draft = await Client.PostAsJsonAsync(
			$"/api/transport/routes/drafts?academicMediumId={mediumId}",
			new { routeName = UniqueName("Planning Route"), routeCode = $"TR{Guid.NewGuid():N}"[..10], startPoint = "School", endPoint = "Park" },
			JsonOptions);
		draft.StatusCode.ShouldBe(HttpStatusCode.OK);
		var route = (await draft.Content.ReadFromJsonAsync<Result<TransportRouteDto>>(JsonOptions))!.Data!;
		var routeUrl = $"/api/transport/routes/{route.Id}";
		var scopeQuery = $"?academicMediumId={mediumId}";
		route.Status.ShouldBe(TransportRecordStatus.Inactive);

		using var editor = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		editor.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			$"{ShikshaMitraSubModulePermissions.RouteManagement},{ShikshaMitraSubmodulePermissions.Transport.RouteManagement.Add}");
		using var forbiddenPublish = await editor.PostAsync($"{routeUrl}/publish{scopeQuery}", null);
		forbiddenPublish.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		using var bypass = await Client.PutAsJsonAsync(
			$"{routeUrl}/status{scopeQuery}",
			new ChangeTransportStatusDto { Status = TransportRecordStatus.Active }, JsonOptions);
		bypass.IsSuccessStatusCode.ShouldBeFalse();

		using var ordered = await Client.PostAsJsonAsync(
			$"{routeUrl}/stops{scopeQuery}",
			new { stops = new[] { new { stopId = stop.Id, order = 1 } } }, JsonOptions);
		ordered.StatusCode.ShouldBe(HttpStatusCode.OK);

		using var scheduled = await Client.PostAsJsonAsync(
			$"{routeUrl}/scheduled-trips{scopeQuery}",
			new
			{
				name = "Morning pickup",
				direction = "Pickup",
				startTime = "07:30",
				endTime = "08:30",
				operatingDays = new[] { 1, 3, 5 },
				seatCapacity = 20,
				stops = new[] { new { stopId = stop.Id, order = 1 } }
			}, JsonOptions);
		scheduled.StatusCode.ShouldBe(HttpStatusCode.OK);

		var replacementStops = new { stops = new[] { new { stopId = alternateStop.Id, order = 1 } } };
		using var replaced = await Client.PostAsJsonAsync($"{routeUrl}/stops{scopeQuery}", replacementStops, JsonOptions);
		replaced.StatusCode.ShouldBe(HttpStatusCode.OK, await replaced.Content.ReadAsStringAsync());
		using var publishWithMissingStop = await Client.PostAsync($"{routeUrl}/publish{scopeQuery}", null);
		publishWithMissingStop.IsSuccessStatusCode.ShouldBeFalse();
		(await publishWithMissingStop.Content.ReadAsStringAsync()).ShouldContain(TransportErrorCodes.RouteStopInvalid);
		using var restored = await Client.PostAsJsonAsync(
			$"{routeUrl}/stops{scopeQuery}",
			new { stops = new[] { new { stopId = stop.Id, order = 1 } } }, JsonOptions);
		restored.StatusCode.ShouldBe(HttpStatusCode.OK, await restored.Content.ReadAsStringAsync());

		var beforeDueCount = await GetTransportFeeDueCountAsync(mediumId);
		using var published = await Client.PostAsync($"{routeUrl}/publish{scopeQuery}", null);
		published.StatusCode.ShouldBe(HttpStatusCode.OK);
		var publishedBody = await published.Content.ReadAsStringAsync();
		publishedBody.ShouldContain("\"publicationStatus\":\"Published\"");
		publishedBody.ShouldContain("\"farePending\":true");
		var planning = await GetAndReadAsync<Result<TransportRoutePlanningDto>>($"{routeUrl}/planning{scopeQuery}");
		var publishedTripStop = planning.Data!.ScheduledTrips.Single().Stops.Single();
		publishedTripStop.ArrivalTime.ShouldBeNull();
		publishedTripStop.DepartureTime.ShouldBeNull();
		var afterwards = await GetAndReadAsync<Result<TransportRouteDto>>($"{routeUrl}{scopeQuery}");
		afterwards.Data!.Status.ShouldBe(TransportRecordStatus.Active);
		afterwards.Data.PickupSchedule!.StartTime.ShouldNotBeNull();
		(await GetTransportFeeDueCountAsync(mediumId)).ShouldBe(beforeDueCount);
		using var removePublishedStop = await Client.PostAsJsonAsync($"{routeUrl}/stops{scopeQuery}", replacementStops, JsonOptions);
		removePublishedStop.IsSuccessStatusCode.ShouldBeFalse();
		(await removePublishedStop.Content.ReadAsStringAsync()).ShouldContain(TransportErrorCodes.RouteStopInvalid);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Publishing_One_Planned_Direction_Should_Preserve_A_Legacy_Both_Route()
	{
		var mediumId = Factory.SeededMediumId;
		var stop = (await CreateStopAsync(mediumId, UniqueName("Legacy Both Stop"), "East")).Data!;
		var scopeQuery = $"?academicMediumId={mediumId}";
		var pickupStart = new DateTimeOffset(2026, 6, 5, 1, 30, 0, TimeSpan.Zero);
		var dropStart = new DateTimeOffset(2026, 6, 5, 8, 30, 0, TimeSpan.Zero);
		using var created = await Client.PostAsJsonAsync($"/api/transport/routes{scopeQuery}", new CreateUpdateTransportRouteDto
		{
			RouteName = UniqueName("Legacy Both"),
			RouteCode = $"TR{Guid.NewGuid():N}"[..10],
			RouteType = "both",
			StartPoint = "Old start",
			EndPoint = "Old end",
			PickupSchedule = new TransportScheduleDto { StartTime = pickupStart, EndTime = pickupStart.AddHours(1) },
			DropoffSchedule = new TransportScheduleDto { StartTime = dropStart, EndTime = dropStart.AddHours(1) }
		}, JsonOptions);
		created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
		var route = (await created.Content.ReadFromJsonAsync<Result<TransportRouteDto>>(JsonOptions))!.Data!;
		var routeUrl = $"/api/transport/routes/{route.Id}";
		using var assignedStops = await Client.PostAsJsonAsync($"{routeUrl}/stops{scopeQuery}",
			new { stops = new[] { new { stopId = stop.Id, order = 1 } } }, JsonOptions);
		assignedStops.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var createdTrip = await Client.PostAsJsonAsync($"{routeUrl}/scheduled-trips{scopeQuery}", new
		{
			name = "Updated pickup",
			direction = "Pickup",
			startTime = "07:15",
			endTime = "08:15",
			operatingDays = new[] { 1 },
			seatCapacity = 20,
			stops = new[] { new { stopId = stop.Id, order = 1, arrivalTime = "07:45" } }
		}, JsonOptions);
		createdTrip.StatusCode.ShouldBe(HttpStatusCode.OK, await createdTrip.Content.ReadAsStringAsync());
		using var published = await Client.PostAsync($"{routeUrl}/publish{scopeQuery}", null);
		published.StatusCode.ShouldBe(HttpStatusCode.OK, await published.Content.ReadAsStringAsync());
		var result = await GetAndReadAsync<Result<TransportRouteDto>>($"{routeUrl}{scopeQuery}");
		result.Data!.RouteType.ShouldBe("both");
		result.Data.PickupSchedule!.StartTime.ShouldBe(pickupStart);
		result.Data.DropoffSchedule!.StartTime.ShouldBe(dropStart);
		result.Data.Status.ShouldBe(TransportRecordStatus.Active);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Manual_Stop_Location_Should_Survive_A_Legacy_Update()
	{
		var mediumId = Factory.SeededMediumId;
		var name = UniqueName("Location Stop");
		using var created = await Client.PostAsJsonAsync(
			$"/api/transport/stops?academicMediumId={mediumId}",
			new { stopName = name, landmark = "Main gate", amount = 450m, approxKmFromSchool = 5m, latitude = 21.17m, longitude = 72.83m },
			JsonOptions);
		created.StatusCode.ShouldBe(HttpStatusCode.OK);
		var original = (await created.Content.ReadFromJsonAsync<Result<TransportStopDto>>(JsonOptions))!.Data!;
		using var updated = await Client.PutAsJsonAsync($"/api/transport/stops/{original.Id}?academicMediumId={mediumId}",
			new { stopName = name, landmark = "North gate", amount = 450m, approxKmFromSchool = 5m }, JsonOptions);
		updated.StatusCode.ShouldBe(HttpStatusCode.OK);
		var stop = (await updated.Content.ReadFromJsonAsync<Result<TransportStopDto>>(JsonOptions))!.Data!;
		stop.Latitude.ShouldBe(21.17m);
		stop.Longitude.ShouldBe(72.83m);
		stop.Amount.ShouldBe(450m);
		stop.ApproxKmFromSchool.ShouldBe(5m);
	}

	private async Task<long> GetTransportFeeDueCountAsync(Guid mediumId)
	{
		var rows = await GetAndReadAsync<Result<PagedResultDto<TransportFeeDueDto>>>(
			$"/api/transport/fees/dues?academicMediumId={mediumId}&pageNumber=1&pageSize=1");
		return rows.Data!.TotalCount;
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicle_Settings_Should_Support_Crud_And_Duplicate_Validation()
	{
		var mediumId = Factory.SeededMediumId;
		// Defaults are added on the first read of a year without settings, so check them in a year no other test uses.
		var newYearId = await CreateOtherTransportYearAsync();
		var defaultVehicleTypes = await GetAndReadAsync<Result<List<TransportVehicleTypeDto>>>(
			$"/api/transport/vehicle-types?academicYearId={newYearId}");
		defaultVehicleTypes.Data.ShouldNotBeNull();
		defaultVehicleTypes.Data!.ShouldContain(row => row.Name == "Bus");
		var defaultDocuments = await GetAndReadAsync<Result<List<TransportRequiredVehicleDocumentDto>>>(
			$"/api/transport/required-vehicle-documents?academicYearId={newYearId}");
		defaultDocuments.Data.ShouldNotBeNull();
		defaultDocuments.Data.ShouldNotBeEmpty();
		defaultDocuments.Data.All(row => !row.IsRequired && !row.Required).ShouldBeTrue();
		var vehicleTypeName = UniqueName("Shuttle");
		var documentName = UniqueName("Permit");
		var serviceName = UniqueName("Alignment");
		var fuelName = UniqueName("Hybrid");

		var createdVehicleType = await PostAndReadAsync<Result<TransportVehicleTypeDto>>(
			$"/api/transport/vehicle-types?academicMediumId={mediumId}",
			new CreateUpdateTransportVehicleTypeDto
			{
				Name = vehicleTypeName,
				ApproxSittingRange = "10-20",
				Description = "Small campus vehicle"
			});
		createdVehicleType.Data.ShouldNotBeNull();

		var duplicateVehicleType = await Client.PostAsJsonAsync(
			$"/api/transport/vehicle-types?academicMediumId={mediumId}",
			new CreateUpdateTransportVehicleTypeDto { Name = vehicleTypeName.ToLowerInvariant() },
			JsonOptions);
		duplicateVehicleType.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var updateVehicleType = await Client.PutAsJsonAsync(
			$"/api/transport/vehicle-types/{createdVehicleType.Data!.Id}?academicMediumId={mediumId}",
			new CreateUpdateTransportVehicleTypeDto
			{
				Name = $"{vehicleTypeName} Updated",
				ApproxSittingRange = "12-24",
				IsActive = false
			},
			JsonOptions);
		updateVehicleType.StatusCode.ShouldBe(HttpStatusCode.OK);

		var deleteVehicleType = await Client.DeleteAsync(
			$"/api/transport/vehicle-types/{createdVehicleType.Data.Id}?academicMediumId={mediumId}");
		deleteVehicleType.StatusCode.ShouldBe(HttpStatusCode.NoContent);

		var createdDocument = await PostAndReadAsync<Result<TransportRequiredVehicleDocumentDto>>(
			$"/api/transport/required-vehicle-documents?academicMediumId={mediumId}",
			new CreateUpdateTransportRequiredVehicleDocumentDto
			{
				Name = documentName,
				MaxSizeMb = 5,
				AcceptedFormats = new List<int> { 0, 1 },
				IsRequired = true
			});
		createdDocument.Data.ShouldNotBeNull();
		createdDocument.Data!.IsRequired.ShouldBeFalse();
		using var updateDocument = await Client.PutAsJsonAsync(
			$"/api/transport/required-vehicle-documents/{createdDocument.Data.Id}?academicMediumId={mediumId}",
			new CreateUpdateTransportRequiredVehicleDocumentDto
			{
				Name = documentName,
				MaxSizeMb = 5,
				AcceptedFormats = new List<int> { 0, 1 },
				IsRequired = true
			},
			JsonOptions);
		updateDocument.StatusCode.ShouldBe(HttpStatusCode.OK);
		var savedDocuments = await GetAndReadAsync<Result<List<TransportRequiredVehicleDocumentDto>>>(
			$"/api/transport/required-vehicle-documents?academicMediumId={mediumId}");
		savedDocuments.Data!.Single(row => row.Id == createdDocument.Data.Id).IsRequired.ShouldBeFalse();
		var duplicateDocument = await Client.PostAsJsonAsync(
			$"/api/transport/required-vehicle-documents?academicMediumId={mediumId}",
			new CreateUpdateTransportRequiredVehicleDocumentDto { Name = documentName, AcceptedFormats = new List<int> { 0 } },
			JsonOptions);
		duplicateDocument.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var createdService = await PostAndReadAsync<Result<TransportServiceTypeDto>>(
			$"/api/transport/servicing-types?academicMediumId={mediumId}",
			new CreateUpdateTransportServiceTypeDto { Name = serviceName });
		createdService.Data.ShouldNotBeNull();
		var duplicateService = await Client.PostAsJsonAsync(
			$"/api/transport/servicing-types?academicMediumId={mediumId}",
			new CreateUpdateTransportServiceTypeDto { Name = serviceName },
			JsonOptions);
		duplicateService.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var createdFuel = await PostAndReadAsync<Result<TransportFuelTypeDto>>(
			$"/api/transport/fuel-types?academicMediumId={mediumId}",
			new CreateUpdateTransportFuelTypeDto { Name = fuelName });
		createdFuel.Data.ShouldNotBeNull();
		var duplicateFuel = await Client.PostAsJsonAsync(
			$"/api/transport/fuel-types?academicMediumId={mediumId}",
			new CreateUpdateTransportFuelTypeDto { Name = fuelName },
			JsonOptions);
		duplicateFuel.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		foreach (var unused in new[]
		{
			(Path: "fuel-types", Id: createdFuel.Data!.Id),
			(Path: "servicing-types", Id: createdService.Data!.Id),
			(Path: "required-vehicle-documents", Id: createdDocument.Data.Id)
		})
		{
			using var delete = await Client.DeleteAsync($"/api/transport/{unused.Path}/{unused.Id}?academicMediumId={mediumId}");
			delete.StatusCode.ShouldBe(HttpStatusCode.NoContent, await delete.Content.ReadAsStringAsync());
		}
	}

	[Theory]
	[InlineData("vehicle-types")]
	[InlineData("fuel-types")]
	[InlineData("servicing-types")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicle_Settings_Should_Reject_Stale_Updates(string settingsPath)
	{
		var mediumId = Factory.SeededMediumId;
		var listPath = $"/api/transport/{settingsPath}?academicMediumId={mediumId}";
		var name = UniqueName("Stamped setting");
		(await Client.GetAsync(listPath)).EnsureSuccessStatusCode();
		var created = await PostAndReadAsync<Result<JsonElement>>(listPath, new { name });
		var id = created.Data.GetProperty("id").GetGuid();
		var stamp = created.Data.GetProperty("concurrencyStamp").GetString();
		stamp.ShouldNotBeNullOrWhiteSpace();

		var rowPath = $"/api/transport/{settingsPath}/{id}?academicMediumId={mediumId}";
		var first = await Client.PutAsJsonAsync(rowPath,
			new { name, description = "First change", concurrencyStamp = stamp }, JsonOptions);
		first.StatusCode.ShouldBe(HttpStatusCode.OK);
		var saved = (await first.Content.ReadFromJsonAsync<Result<JsonElement>>(JsonOptions))!.Data;
		saved.GetProperty("concurrencyStamp").GetString().ShouldNotBe(stamp);

		var stale = await Client.PutAsJsonAsync(rowPath, new { name, isActive = false, concurrencyStamp = stamp }, JsonOptions);
		stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);

		var list = await GetAndReadAsync<Result<List<JsonElement>>>(listPath);
		var row = list.Data!.Single(item => item.GetProperty("id").GetGuid() == id);
		row.GetProperty("description").GetString().ShouldBe("First change");
		row.GetProperty("isActive").GetBoolean().ShouldBeTrue();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicle_Settings_Should_Preserve_Or_Clear_The_Service_Interval()
	{
		var mediumId = Factory.SeededMediumId;
		var otherMediumId = await GetOtherMediumIdAsync(mediumId);
		var name = UniqueName("Routine Service");
		var listPath = $"/api/transport/servicing-types?academicMediumId={mediumId}";
		(await Client.GetAsync(listPath)).EnsureSuccessStatusCode();
		var created = await PostAndReadAsync<Result<JsonElement>>(listPath, new { name, defaultServiceIntervalDays = 30 });
		var id = created.Data.GetProperty("id").GetGuid();
		created.Data.GetProperty("defaultServiceIntervalDays").GetInt32().ShouldBe(30);

		var rowPath = $"/api/transport/servicing-types/{id}?academicMediumId={mediumId}";
		var optionsPath = $"/api/transport/servicing-types/options?academicMediumId={mediumId}";
		(await Client.PutAsJsonAsync(rowPath, new { name, isActive = false }, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);
		var inactive = await GetAndReadAsync<Result<List<JsonElement>>>(optionsPath);
		inactive.Data!.ShouldNotContain(row => row.GetProperty("id").GetGuid() == id);
		(await Client.PutAsJsonAsync(rowPath, new { name, isActive = true }, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);
		var active = await GetAndReadAsync<Result<List<JsonElement>>>(optionsPath);
		var option = active.Data!.Single(row => row.GetProperty("id").GetGuid() == id);
		option.GetProperty("name").GetString().ShouldBe(name);
		option.GetProperty("label").GetString().ShouldBe(name);
		option.GetProperty("value").GetString().ShouldBe(id.ToString());
		option.GetProperty("defaultServiceIntervalDays").GetInt32().ShouldBe(30);

		var otherMediumOptions = await GetAndReadAsync<Result<List<JsonElement>>>(
			$"/api/transport/servicing-types/options?academicMediumId={otherMediumId}");
		otherMediumOptions.Data!.ShouldContain(row => row.GetProperty("id").GetGuid() == id);
		var otherYearId = await CreateOtherTransportYearAsync();
		var wrongYear = await Client.PutAsJsonAsync($"/api/transport/servicing-types/{id}?academicYearId={otherYearId}",
			new { name, defaultServiceIntervalDays = 60 }, JsonOptions);
		wrongYear.StatusCode.ShouldBe(HttpStatusCode.NotFound);

		var clear = await Client.PutAsJsonAsync(rowPath, new { name, defaultServiceIntervalDays = (int?)null }, JsonOptions);
		clear.StatusCode.ShouldBe(HttpStatusCode.OK);
		var list = await GetAndReadAsync<Result<List<JsonElement>>>(listPath);
		var row = list.Data!.Single(row => row.GetProperty("id").GetGuid() == id);
		row.GetProperty("defaultServiceIntervalDays").ValueKind.ShouldBe(JsonValueKind.Null);
	}

	[Theory]
	[InlineData("vehicle-types", "approxSittingRange", "101-120")]
	[InlineData("vehicle-types", "approxSittingRange", "30-12")]
	[InlineData("vehicle-types", "approxSittingRange", "12")]
	[InlineData("servicing-types", "defaultServiceIntervalDays", 0)]
	[InlineData("servicing-types", "defaultServiceIntervalDays", -1)]
	[InlineData("servicing-types", "defaultServiceIntervalDays", 1.5)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicle_Settings_Should_Reject_Invalid_Numeric_Fields(string settingsPath, string field, object value)
	{
		var response = await Client.PostAsJsonAsync($"/api/transport/{settingsPath}?academicMediumId={Factory.SeededMediumId}",
			new Dictionary<string, object> { ["name"] = UniqueName("Invalid"), [field] = value }, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Theory]
	[InlineData("vehicle-types")]
	[InlineData("fuel-types")]
	[InlineData("servicing-types")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicle_Settings_Should_Reject_Overlong_Names_And_Descriptions(string settingsPath)
	{
		var listPath = $"/api/transport/{settingsPath}?academicMediumId={Factory.SeededMediumId}";
		var longName = await Client.PostAsJsonAsync(listPath, new { name = new string('n', 101) }, JsonOptions);
		longName.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var longDescription = await Client.PostAsJsonAsync(listPath,
			new { name = UniqueName("Overlong Description"), description = new string('d', 501) }, JsonOptions);
		longDescription.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicles_Should_Retain_Stored_Inactive_Types_But_Reject_New_Inactive_Selections(bool isVehicleType)
	{
		var mediumId = Factory.SeededMediumId;
		var available = await GetVehicleSetupAsync(mediumId);
		var settingsPath = isVehicleType ? "vehicle-types" : "fuel-types";
		var name = UniqueName("Inactive type");
		var created = await PostAndReadAsync<Result<JsonElement>>($"/api/transport/{settingsPath}?academicMediumId={mediumId}", new { name });
		var id = created.Data.GetProperty("id").GetGuid();
		var vehicleTypeId = isVehicleType ? id : available.VehicleTypeId;
		var fuelTypeId = isVehicleType ? available.FuelTypeId : id;
		var registrationNo = UniqueRegistrationNo();
		var existing = (await CreateVehicleAsync(mediumId, vehicleTypeId, fuelTypeId, registrationNo)).Data!;
		var otherRegistrationNo = UniqueRegistrationNo();
		var other = (await CreateVehicleAsync(mediumId, available.VehicleTypeId, available.FuelTypeId, otherRegistrationNo)).Data!;
		(await Client.PutAsJsonAsync($"/api/transport/{settingsPath}/{id}?academicMediumId={mediumId}",
			new { name, isActive = false }, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);

		var options = await GetAndReadAsync<Result<List<TransportOptionDto>>>($"/api/transport/{settingsPath}/options?academicMediumId={mediumId}");
		options.Data!.ShouldNotContain(row => row.Id == id);

		var keep = BuildVehicleInput(vehicleTypeId, fuelTypeId, registrationNo);
		keep.Description = "Updated with the same saved choice";
		var kept = await Client.PutAsJsonAsync($"/api/transport/vehicles/{existing.Id}?academicMediumId={mediumId}", keep, JsonOptions);
		kept.StatusCode.ShouldBe(HttpStatusCode.OK);
		var saved = (await kept.Content.ReadFromJsonAsync<Result<TransportVehicleDto>>(JsonOptions))!.Data!;
		saved.VehicleTypeId.ShouldBe(vehicleTypeId);
		saved.FuelTypeId.ShouldBe(fuelTypeId);
		saved.Description.ShouldBe(keep.Description);
		(isVehicleType ? saved.VehicleType : saved.FuelType).ShouldBe(name);

		var newSelection = await Client.PostAsJsonAsync($"/api/transport/vehicles?academicMediumId={mediumId}",
			BuildVehicleInput(vehicleTypeId, fuelTypeId, UniqueRegistrationNo()), JsonOptions);
		var changedSelection = await Client.PutAsJsonAsync($"/api/transport/vehicles/{other.Id}?academicMediumId={mediumId}",
			BuildVehicleInput(vehicleTypeId, fuelTypeId, otherRegistrationNo), JsonOptions);
		foreach (var response in new[] { newSelection, changedSelection })
		{
			response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			var error = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
			error.GetProperty("errorCode").GetString().ShouldBe(isVehicleType ? "TR:Vehicle:040005" : "TR:Vehicle:040006");
		}
	}


	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicle_Settings_Should_Preserve_An_Unchanged_Legacy_Seat_Range()
	{
		var mediumId = Factory.SeededMediumId;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var typeId = Guid.NewGuid();
		var name = UniqueName("Legacy range");
		(await Client.GetAsync($"/api/transport/vehicle-types?academicMediumId={mediumId}")).EnsureSuccessStatusCode();
		const string legacyRange = "Up to 150";
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var repository = scope.ServiceProvider.GetRequiredService<IRepository<TransportVehicleType, Guid>>();
		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var legacyType = new TransportVehicleType(typeId, tenantId, mediumId, name, legacyRange, null);
			legacyType.SetAcademicYear(Factory.SeededAcademicYearId);
			await repository.InsertAsync(legacyType);
			await uow.CompleteAsync();
		}

		var rowPath = $"/api/transport/vehicle-types/{typeId}?academicMediumId={mediumId}";
		var preserve = await Client.PutAsJsonAsync(rowPath, new { name, approxSittingRange = legacyRange, isActive = false }, JsonOptions);
		preserve.StatusCode.ShouldBe(HttpStatusCode.OK);
		var preserved = (await preserve.Content.ReadFromJsonAsync<Result<TransportVehicleTypeDto>>(JsonOptions))!.Data!;
		preserved.ApproxSittingRange.ShouldBe(legacyRange);
		preserved.IsActive.ShouldBeFalse();

		var invalidChange = await Client.PutAsJsonAsync(rowPath, new { name, approxSittingRange = "20-150" }, JsonOptions);
		invalidChange.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var clear = await Client.PutAsJsonAsync(rowPath, new { name, approxSittingRange = (string?)null, isActive = false }, JsonOptions);
		clear.StatusCode.ShouldBe(HttpStatusCode.OK);
		var cleared = (await clear.Content.ReadFromJsonAsync<Result<TransportVehicleTypeDto>>(JsonOptions))!.Data!;
		cleared.ApproxSittingRange.ShouldBeNull();
	}

	[Theory]
	[InlineData("vehicle-types", ShikshaMitraSubmodulePermissions.Transport.Settings_VehicleType.View, "TR:Setting:030001")]
	[InlineData("fuel-types", ShikshaMitraSubmodulePermissions.Transport.Settings_FuelType.View, "TR:Setting:030004")]
	[InlineData("servicing-types", ShikshaMitraSubmodulePermissions.Transport.Settings_ServicingType.View, "TR:Setting:030003")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicle_Settings_Should_Keep_Duplicate_Codes_And_Deny_Read_Only_Writes(
		string settingsPath, string viewPermission, string duplicateCode)
	{
		var mediumId = Factory.SeededMediumId;
		var listPath = $"/api/transport/{settingsPath}?academicMediumId={mediumId}";
		var name = UniqueName("Reserved name");
		(await Client.GetAsync(listPath)).EnsureSuccessStatusCode();
		var created = await PostAndReadAsync<Result<JsonElement>>(listPath, new { name, isActive = false });
		var id = created.Data.GetProperty("id").GetGuid();
		var rowPath = $"/api/transport/{settingsPath}/{id}?academicMediumId={mediumId}";
		var duplicate = await Client.PostAsJsonAsync(listPath, new { name = $"  {name.ToLowerInvariant()}  " }, JsonOptions);
		duplicate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var error = await duplicate.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		error.GetProperty("errorCode").GetString().ShouldBe(duplicateCode);

		using var reader = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		reader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, viewPermission);
		(await reader.GetAsync(listPath)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await reader.PostAsJsonAsync(listPath, new { name = UniqueName("Forbidden") }, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await reader.PutAsJsonAsync(rowPath, new { name, isActive = true }, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await reader.DeleteAsync(rowPath)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}


	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicles_Should_Create_List_Detail_Update_Status_And_Share_Within_Academic_Year()
	{
		var mediumId = Factory.SeededMediumId;
		var otherMediumId = await GetOtherMediumIdAsync(mediumId);
		var setup = await GetVehicleSetupAsync(mediumId);
		var registrationNo = UniqueRegistrationNo();

		var created = await CreateVehicleAsync(mediumId, setup.VehicleTypeId, setup.FuelTypeId, registrationNo);
		created.Data.ShouldNotBeNull();
		created.Data!.Status.ShouldBe(TransportVehicleStatus.Active);
		created.Data.RegistrationNo.ShouldBe(registrationNo);

		var list = await GetAndReadAsync<Result<PagedResultDto<TransportVehicleDto>>>(
			$"/api/transport/vehicles?academicMediumId={mediumId}&pageNumber=1&pageSize=10&search={registrationNo}");
		list.Data.ShouldNotBeNull();
		list.Data!.Items.Count(row => row.Id == created.Data.Id).ShouldBe(1);

		var shared = await GetAndReadAsync<Result<PagedResultDto<TransportVehicleDto>>>(
			$"/api/transport/vehicles?academicMediumId={otherMediumId}&pageNumber=1&pageSize=10&search={registrationNo}");
		shared.Data.ShouldNotBeNull();
		shared.Data!.Items.ShouldContain(row => row.Id == created.Data.Id);

		var detail = await GetAndReadAsync<Result<TransportVehicleDto>>(
			$"/api/transport/vehicles/{created.Data.Id}?academicMediumId={mediumId}");
		detail.Data.ShouldNotBeNull();
		detail.Data!.VehicleTypeId.ShouldBe(setup.VehicleTypeId);

		var updateInput = BuildVehicleInput(setup.VehicleTypeId, setup.FuelTypeId, registrationNo);
		updateInput.VehicleName = "Updated fleet vehicle";
		updateInput.SeatingCapacity = 42;
		var updateResponse = await Client.PutAsJsonAsync(
			$"/api/transport/vehicles/{created.Data.Id}?academicMediumId={mediumId}",
			updateInput,
			JsonOptions);
		updateResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var updated = await updateResponse.Content.ReadFromJsonAsync<Result<TransportVehicleDto>>(JsonOptions);
		updated!.Data!.VehicleName.ShouldBe("Updated fleet vehicle");
		updated.Data.SeatingCapacity.ShouldBe(42);

		var statusResponse = await Client.PutAsJsonAsync(
			$"/api/transport/vehicles/{created.Data.Id}/status?academicMediumId={mediumId}",
			new ChangeTransportVehicleStatusDto { Status = TransportVehicleStatus.Maintenance, Remarks = "Service due" },
			JsonOptions);
		statusResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var statusBody = await statusResponse.Content.ReadFromJsonAsync<Result<TransportVehicleDto>>(JsonOptions);
		statusBody!.Data!.Status.ShouldBe(TransportVehicleStatus.Maintenance);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicle_Documents_Should_Upload_List_Download_Replace_Delete_And_Reject_Invalid_File()
	{
		var mediumId = Factory.SeededMediumId;
		var setup = await GetVehicleSetupAsync(mediumId);
		var vehicle = (await CreateVehicleAsync(mediumId, setup.VehicleTypeId, setup.FuelTypeId, UniqueRegistrationNo())).Data!;

		var requiredDocument = (await PostAndReadAsync<Result<TransportRequiredVehicleDocumentDto>>(
			$"/api/transport/required-vehicle-documents?academicMediumId={mediumId}",
			new CreateUpdateTransportRequiredVehicleDocumentDto
			{
				Name = UniqueName("Vehicle document"),
				MaxSizeMb = 5,
				AcceptedFormats = new List<int> { 0, 1 }
			})).Data!;

		var pending = await GetAndReadAsync<Result<List<TransportVehicleDocumentDto>>>(
			$"/api/transport/vehicles/{vehicle.Id}/documents?academicMediumId={mediumId}");
		pending.Data.ShouldNotBeNull();
		pending.Data!.ShouldContain(row => row.RequiredDocumentId == requiredDocument.Id && row.Status == "Pending");

		using var upload = BuildDocumentUpload(requiredDocument.Id, "vehicle-permit.pdf", MinimalPdfBytes, "application/pdf");
		var uploadResponse = await Client.PostAsync(
			$"/api/transport/vehicles/{vehicle.Id}/documents?academicMediumId={mediumId}",
			upload);
		uploadResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var uploaded = await uploadResponse.Content.ReadFromJsonAsync<Result<TransportVehicleDocumentDto>>(JsonOptions);
		uploaded!.Data.ShouldNotBeNull();
		uploaded.Data!.Status.ShouldBe("Uploaded");
		await AssertSettingsDeletionBlockedAsync("vehicle-document", requiredDocument.Id, mediumId);
		using var deleteDocumentSetting = await Client.DeleteAsync(
			$"/api/transport/required-vehicle-documents/{requiredDocument.Id}?academicMediumId={mediumId}");
		deleteDocumentSetting.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await deleteDocumentSetting.Content.ReadAsStringAsync()).ShouldContain(TransportErrorCodes.VehicleDocumentInUse);

		var download = await Client.GetAsync(
			$"/api/transport/vehicles/{vehicle.Id}/documents/{uploaded.Data.Id}?academicMediumId={mediumId}");
		download.StatusCode.ShouldBe(HttpStatusCode.OK);
		var downloadedBytes = await download.Content.ReadAsByteArrayAsync();
		downloadedBytes.Take(4).ShouldBe(MinimalPdfBytes.Take(4));

		using var replace = BuildDocumentUpload(requiredDocument.Id, "vehicle-permit-updated.pdf", MinimalPdfBytes, "application/pdf");
		var replaceResponse = await Client.PutAsync(
			$"/api/transport/vehicles/{vehicle.Id}/documents/{uploaded.Data.Id}?academicMediumId={mediumId}",
			replace);
		replaceResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		using var invalid = BuildDocumentUpload(requiredDocument.Id, "bad.pdf", Encoding.UTF8.GetBytes("not a pdf"), "application/pdf");
		var invalidResponse = await Client.PostAsync(
			$"/api/transport/vehicles/{vehicle.Id}/documents?academicMediumId={mediumId}",
			invalid);
		invalidResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var delete = await Client.DeleteAsync(
			$"/api/transport/vehicles/{vehicle.Id}/documents/{uploaded.Data.Id}?academicMediumId={mediumId}");
		delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicle_Compliance_And_Maintenance_Should_Save_And_List()
	{
		var mediumId = Factory.SeededMediumId;
		var setup = await GetVehicleSetupAsync(mediumId);
		var vehicle = (await CreateVehicleAsync(mediumId, setup.VehicleTypeId, setup.FuelTypeId, UniqueRegistrationNo())).Data!;
		foreach (var linked in new[]
		{
			(Path: "vehicle-types", Kind: "vehicle-type", Id: setup.VehicleTypeId, Code: TransportErrorCodes.VehicleTypeInUse),
			(Path: "fuel-types", Kind: "fuel-type", Id: setup.FuelTypeId, Code: TransportErrorCodes.FuelTypeInUse)
		})
		{
			await AssertSettingsDeletionBlockedAsync(linked.Kind, linked.Id, mediumId);
			using var delete = await Client.DeleteAsync($"/api/transport/{linked.Path}/{linked.Id}?academicMediumId={mediumId}");
			delete.StatusCode.ShouldBe(HttpStatusCode.Conflict);
			(await delete.Content.ReadAsStringAsync()).ShouldContain(linked.Code);
		}

		var complianceResponse = await Client.PutAsJsonAsync(
			$"/api/transport/vehicles/{vehicle.Id}/compliance?academicMediumId={mediumId}",
			new TransportVehicleComplianceDto
			{
				InsuranceCompany = "National Insurance",
				PolicyNo = UniqueName("POL"),
				InsuranceIssueDate = DateTime.UtcNow.Date,
				InsuranceExpiryDate = DateTime.UtcNow.Date.AddYears(1),
				CoverageAmount = 100000,
				PucCertificateNo = UniqueName("PUC"),
				PucIssueDate = DateTime.UtcNow.Date,
				PucExpiryDate = DateTime.UtcNow.Date.AddMonths(6)
			},
			JsonOptions);
		complianceResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var compliance = await complianceResponse.Content.ReadFromJsonAsync<Result<TransportVehicleComplianceDto>>(JsonOptions);
		compliance!.Data!.PolicyNo.ShouldNotBeNullOrWhiteSpace();

		var serviceName = UniqueName("Routine Maintenance");
		var service = (await PostAndReadAsync<Result<TransportServiceTypeDto>>(
			$"/api/transport/servicing-types?academicMediumId={mediumId}", new { name = serviceName })).Data!;
		using var maintenance = BuildMaintenanceUpload(serviceName, DateTime.UtcNow.Date, MinimalPngBytes);
		var maintenanceResponse = await Client.PostAsync(
			$"/api/transport/vehicles/{vehicle.Id}/maintenance-records?academicMediumId={mediumId}",
			maintenance);
		maintenanceResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var createdMaintenance = await maintenanceResponse.Content.ReadFromJsonAsync<Result<TransportVehicleMaintenanceRecordDto>>(JsonOptions);
		createdMaintenance!.Data!.ServiceType.Single().ShouldBe(serviceName);

		var deactivate = await Client.PutAsJsonAsync($"/api/transport/servicing-types/{service.Id}?academicMediumId={mediumId}",
			new { name = $"{serviceName} Renamed", isActive = false }, JsonOptions);
		deactivate.StatusCode.ShouldBe(HttpStatusCode.OK);
		await AssertSettingsDeletionBlockedAsync("servicing-type", service.Id, mediumId);
		using var deleteService = await Client.DeleteAsync($"/api/transport/servicing-types/{service.Id}?academicMediumId={mediumId}");
		deleteService.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await deleteService.Content.ReadAsStringAsync()).ShouldContain(TransportErrorCodes.ServiceTypeInUse);

		var list = await GetAndReadAsync<Result<PagedResultDto<TransportVehicleMaintenanceRecordDto>>>(
			$"/api/transport/vehicles/{vehicle.Id}/maintenance-records?academicMediumId={mediumId}&pageNumber=1&pageSize=10");
		list.Data.ShouldNotBeNull();
		list.Data!.Items.Single(row => row.Id == createdMaintenance.Data.Id).ServiceType.Single().ShouldBe(serviceName);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Staff_Should_Create_List_Update_Status_And_Share_Within_Academic_Year()
	{
		var mediumId = Factory.SeededMediumId;
		var otherMediumId = await GetOtherMediumIdAsync(mediumId);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "TransportDriver");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);

		var created = await CreateTransportStaffAsync(
			mediumId,
			employee.Id,
			TransportStaffRole.Driver,
			"DL-REGRESSION-01");
		created.Data.ShouldNotBeNull();
		created.Data!.EmployeeId.ShouldBe(employee.Id);
		created.Data.RoleId.ShouldBe(TransportStaffRole.Driver);
		created.Data.Status.ShouldBe(TransportStaffStatus.Active);

		var duplicate = await Client.PostAsJsonAsync(
			$"/api/transport/staff?academicMediumId={mediumId}",
			new CreateUpdateTransportStaffDto
			{
				EmployeeId = employee.Id,
				Role = TransportStaffRole.Driver,
				LicenseNo = "DL-DUPLICATE",
				LicenseExpiryDate = DateTime.UtcNow.Date.AddYears(2),
				ExperienceYears = 3
			},
			JsonOptions);
		duplicate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var list = await GetAndReadAsync<Result<PagedResultDto<TransportStaffDto>>>(
			$"/api/transport/staff?academicMediumId={mediumId}&pageNumber=1&pageSize=10&search={Uri.EscapeDataString(employee.FirstName)}&role={(int)TransportStaffRole.Driver}&status={(int)TransportStaffStatus.Active}");
		list.Data.ShouldNotBeNull();
		list.Data!.Items.ShouldContain(row => row.Id == created.Data.Id);

		var shared = await GetAndReadAsync<Result<PagedResultDto<TransportStaffDto>>>(
			$"/api/transport/staff?academicMediumId={otherMediumId}&pageNumber=1&pageSize=10&search={Uri.EscapeDataString(employee.FirstName)}");
		shared.Data.ShouldNotBeNull();
		shared.Data!.Items.ShouldContain(row => row.Id == created.Data.Id);

		var detail = await GetAndReadAsync<Result<TransportStaffDto>>(
			$"/api/transport/staff/{created.Data.Id}?academicMediumId={mediumId}");
		detail.Data.ShouldNotBeNull();
		detail.Data!.EmployeeId.ShouldBe(employee.Id);

		var updateResponse = await Client.PutAsJsonAsync(
			$"/api/transport/staff/{created.Data.Id}?academicMediumId={mediumId}",
			new CreateUpdateTransportStaffDto
			{
				EmployeeId = employee.Id,
				Role = TransportStaffRole.Driver,
				LicenseNo = "DL-UPDATED-01",
				LicenseExpiryDate = DateTime.UtcNow.Date.AddYears(4),
				ExperienceYears = 7,
				Remarks = "Updated by regression test"
			},
			JsonOptions);
		updateResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var updated = await updateResponse.Content.ReadFromJsonAsync<Result<TransportStaffDto>>(JsonOptions);
		updated!.Data!.LicenseNo.ShouldBe("DL-UPDATED-01");
		updated.Data.ExperienceYears.ShouldBe(7);

		var statusResponse = await Client.PutAsJsonAsync(
			$"/api/transport/staff/{created.Data.Id}/status?academicMediumId={mediumId}",
			new ChangeTransportStaffStatusDto
			{
				Status = TransportStaffStatus.Inactive,
				Remarks = "No longer assigned to transport"
			},
			JsonOptions);
		statusResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var statusBody = await statusResponse.Content.ReadFromJsonAsync<Result<TransportStaffDto>>(JsonOptions);
		statusBody!.Data!.Status.ShouldBe(TransportStaffStatus.Inactive);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Route_Assignment_Should_Assign_List_History_Block_Conflicts_And_Unassign()
	{
		var mediumId = Factory.SeededMediumId;
		var setup = await GetVehicleSetupAsync(mediumId);
		var vehicle = (await CreateVehicleAsync(mediumId, setup.VehicleTypeId, setup.FuelTypeId, UniqueRegistrationNo())).Data!;
		var route = (await CreateRouteAsync(mediumId, UniqueName("Assigned Route"))).Data!;
		var otherRoute = (await CreateRouteAsync(mediumId, UniqueName("Conflict Route"))).Data!;
		var driverEmployee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "TransportDriverAssign");
		var conductorEmployee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "TransportConductorAssign");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, driverEmployee.Id);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, conductorEmployee.Id);
		var driver = (await CreateTransportStaffAsync(mediumId, driverEmployee.Id, TransportStaffRole.Driver, "DL-ASSIGN-01")).Data!;
		var conductor = (await CreateTransportStaffAsync(mediumId, conductorEmployee.Id, TransportStaffRole.Conductor)).Data!;

		var vehicleOptionsBefore = await GetAndReadAsync<Result<List<JsonElement>>>(
			$"/api/transport/vehicles/options?academicMediumId={mediumId}&onlyAssignable=true");
		vehicleOptionsBefore.Data.ShouldNotBeNull();
		vehicleOptionsBefore.Data!.Single(row => row.GetProperty("id").GetGuid() == vehicle.Id)
			.GetProperty("seatingCapacity").GetInt32().ShouldBe(vehicle.SeatingCapacity);

		var staffOptionsBefore = await GetAndReadAsync<Result<List<TransportOptionDto>>>(
			$"/api/transport/staff/options?academicMediumId={mediumId}&role={(int)TransportStaffRole.Driver}&onlyAssignable=true");
		staffOptionsBefore.Data.ShouldNotBeNull();
		staffOptionsBefore.Data!.ShouldContain(row => row.Id == driver.Id);

		var assignmentResponse = await Client.PostAsJsonAsync(
			$"/api/transport/routes/{route.Id}/vehicle-assignment?academicMediumId={mediumId}",
			new AssignTransportRouteVehicleDto
			{
				VehicleId = vehicle.Id,
				DriverStaffId = driver.Id,
				ConductorStaffId = conductor.Id,
				EffectiveFrom = DateTime.UtcNow.Date,
				Remarks = "Initial regression assignment"
			},
			JsonOptions);
		assignmentResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var assignment = await assignmentResponse.Content.ReadFromJsonAsync<Result<TransportRouteAssignmentDto>>(JsonOptions);
		assignment!.Data.ShouldNotBeNull();
		assignment.Data!.RouteId.ShouldBe(route.Id);
		assignment.Data.VehicleId.ShouldBe(vehicle.Id);
		assignment.Data.DriverStaffId.ShouldBe(driver.Id);
		assignment.Data.ConductorStaffId.ShouldBe(conductor.Id);
		assignment.Data.IsCurrent.ShouldBeTrue();

		var currentAssignment = await GetAndReadAsync<Result<TransportRouteAssignmentDto?>>(
			$"/api/transport/routes/{route.Id}/vehicle-assignment?academicMediumId={mediumId}");
		currentAssignment.Data.ShouldNotBeNull();
		currentAssignment.Data!.Id.ShouldBe(assignment.Data.Id);

		var routeDetail = await GetAndReadAsync<Result<TransportRouteDto>>(
			$"/api/transport/routes/{route.Id}?academicMediumId={mediumId}");
		routeDetail.Data.ShouldNotBeNull();
		routeDetail.Data!.VehicleAssignment.ShouldNotBeNull();
		routeDetail.Data.VehicleAssignment!.DriverStaffId.ShouldBe(driver.Id);

		var vehicleOptionsAfter = await GetAndReadAsync<Result<List<TransportOptionDto>>>(
			$"/api/transport/vehicles/options?academicMediumId={mediumId}&onlyAssignable=true");
		vehicleOptionsAfter.Data.ShouldNotBeNull();
		vehicleOptionsAfter.Data!.ShouldNotContain(row => row.Id == vehicle.Id);

		var staffOptionsAfter = await GetAndReadAsync<Result<List<TransportOptionDto>>>(
			$"/api/transport/staff/options?academicMediumId={mediumId}&role={(int)TransportStaffRole.Driver}&onlyAssignable=true");
		staffOptionsAfter.Data.ShouldNotBeNull();
		staffOptionsAfter.Data!.ShouldNotContain(row => row.Id == driver.Id);

		var routeVehicleHistory = await GetAndReadAsync<Result<PagedResultDto<TransportVehicleHistoryRowDto>>>(
			$"/api/transport/routes/{route.Id}/vehicle-history?academicMediumId={mediumId}&pageNumber=1&pageSize=10");
		routeVehicleHistory.Data.ShouldNotBeNull();
		routeVehicleHistory.Data!.Items.ShouldContain(row => row.Id == assignment.Data.Id && row.IsCurrent);

		var routeDriverHistory = await GetAndReadAsync<Result<PagedResultDto<TransportVehicleHistoryRowDto>>>(
			$"/api/transport/routes/{route.Id}/driver-conductor-history?academicMediumId={mediumId}&pageNumber=1&pageSize=10");
		routeDriverHistory.Data.ShouldNotBeNull();
		routeDriverHistory.Data!.Items.ShouldContain(row => row.DriverStaffId == driver.Id && row.ConductorStaffId == conductor.Id);

		var vehicleRouteHistory = await GetAndReadAsync<Result<PagedResultDto<TransportVehicleHistoryRowDto>>>(
			$"/api/transport/vehicles/{vehicle.Id}/route-history?academicMediumId={mediumId}&pageNumber=1&pageSize=10");
		vehicleRouteHistory.Data.ShouldNotBeNull();
		vehicleRouteHistory.Data!.Items.ShouldContain(row => row.RouteId == route.Id && row.VehicleId == vehicle.Id);

		var vehicleDriverHistory = await GetAndReadAsync<Result<PagedResultDto<TransportVehicleHistoryRowDto>>>(
			$"/api/transport/vehicles/{vehicle.Id}/driver-history?academicMediumId={mediumId}&pageNumber=1&pageSize=10");
		vehicleDriverHistory.Data.ShouldNotBeNull();
		vehicleDriverHistory.Data!.Items.ShouldContain(row => row.DriverStaffId == driver.Id && row.ConductorStaffId == conductor.Id);

		var conflict = await Client.PostAsJsonAsync(
			$"/api/transport/routes/{otherRoute.Id}/vehicle-assignment?academicMediumId={mediumId}",
			new AssignTransportRouteVehicleDto
			{
				VehicleId = vehicle.Id,
				DriverStaffId = driver.Id,
				ConductorStaffId = conductor.Id,
				EffectiveFrom = DateTime.UtcNow.Date
			},
			JsonOptions);
		conflict.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var deleteResponse = await Client.DeleteAsync(
			$"/api/transport/routes/{route.Id}/vehicle-assignment?academicMediumId={mediumId}");
		deleteResponse.StatusCode.ShouldBe(HttpStatusCode.NoContent);

		var assignmentAfterDelete = await GetAndReadAsync<Result<TransportRouteAssignmentDto?>>(
			$"/api/transport/routes/{route.Id}/vehicle-assignment?academicMediumId={mediumId}");
		assignmentAfterDelete.Data.ShouldBeNull();

		var reassignmentResponse = await Client.PostAsJsonAsync(
			$"/api/transport/routes/{otherRoute.Id}/vehicle-assignment?academicMediumId={mediumId}",
			new AssignTransportRouteVehicleDto
			{
				VehicleId = vehicle.Id,
				DriverStaffId = driver.Id,
				EffectiveFrom = DateTime.UtcNow.Date.AddDays(1),
				Remarks = "Reassigned after unassign"
			},
			JsonOptions);
		reassignmentResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var reassignment = await reassignmentResponse.Content.ReadFromJsonAsync<Result<TransportRouteAssignmentDto>>(JsonOptions);
		reassignment!.Data!.RouteId.ShouldBe(otherRoute.Id);
		reassignment.Data.ConductorStaffId.ShouldBeNull();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Transport_Applications_Should_Approve_Student_And_Create_Member_Assignment()
	{
		var mediumId = Factory.SeededMediumId;
		var student = await CreateTransportPassengerAsync();
		var admissionNumber = await LinkTransportPassengerAdmissionAsync(student.Id, student.FirstName);
		var stop = (await CreateStopAsync(mediumId, UniqueName("Member Stop"), "Passenger")).Data!;
		var route = (await CreateRouteAsync(mediumId, UniqueName("Member Route"))).Data!;
		await AssignRouteStopsAsync(mediumId, route.Id, stop.Id);

		var candidates = await GetAndReadAsync<Result<PagedResultDto<TransportMemberCandidateDto>>>(
			$"/api/transport/member-candidates?academicMediumId={mediumId}&memberType={(int)TransportMemberType.Student}&search={Uri.EscapeDataString(student.FirstName)}&pageNumber=1&pageSize=10");
		candidates.Data.ShouldNotBeNull();
		var candidate = candidates.Data!.Items.Single(row => row.SourceId == student.Id);
		candidate.MemberType.ShouldBe(TransportMemberType.Student);
		candidate.GrNumber.ShouldBeNull();
		candidate.ApplicationNumber.ShouldBe(admissionNumber);
		candidate.StandardIsIntended.ShouldBe(true);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			candidate.BoardName.ShouldBe((await services.GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(Factory.SeededBoardId)).Name);
			candidate.MediumName.ShouldBe((await services.GetRequiredService<IRepository<EducationMedium, Guid>>().GetAsync(mediumId)).Name);
			candidate.StandardName.ShouldBe((await services.GetRequiredService<IRepository<Standard, Guid>>().GetAsync(Factory.SeededStandardId)).Name);
			await uow.CompleteAsync();
		}

		var application = await CreateTransportApplicationAsync(
			mediumId,
			new CreateUpdateTransportApplicationDto
			{
				ApplicationType = TransportApplicationType.NewEnrollment,
				MemberType = TransportMemberType.Student,
				StudentId = student.Id,
				RequestedStopId = stop.Id,
				PickupType = "Pickup",
				Landmark = "Near library",
				AreaLocality = "North block",
				Description = "Student transport enrollment"
			});
		application.ApplicationNumber.ShouldBe(admissionNumber);
		application.BoardName.ShouldBe(candidate.BoardName);
		application.MediumName.ShouldBe(candidate.MediumName);
		application.StandardName.ShouldBe(candidate.StandardName);
		application.StandardIsIntended.ShouldBe(true);
		var formattedGr = $"GR-{Guid.NewGuid():N}"[..16];
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var students = services.GetRequiredService<IStudentRepository>();
			var records = await students.GetQueryableWithoutAutoIncludesAsync();
			var record = await records.SingleAsync(row => row.Id == student.Id);
			record.AssignGrNumber(formattedGr);
			record.UpdateAcademicPlacement(Factory.SeededAcademicYearId, Factory.SeededBoardId, mediumId,
				Factory.SeededMediumStageId, Factory.SeededStandardId, Factory.SeededDivisionId);
			await students.UpdateAsync(record);
			await uow.CompleteAsync();
		}
		var byGr = await GetAndReadAsync<Result<PagedResultDto<TransportMemberCandidateDto>>>(
			$"/api/transport/member-candidates?academicMediumId={mediumId}&memberType={(int)TransportMemberType.Student}&search={formattedGr}&excludeExisting=false");
		var matchedByGr = byGr.Data!.Items.Single(row => row.SourceId == student.Id);
		matchedByGr.GrNumber.ShouldBe(formattedGr);
		matchedByGr.ApplicationNumber.ShouldBeNull();
		matchedByGr.StandardIsIntended.ShouldBe(false);
		var reopened = await GetAndReadAsync<Result<TransportApplicationDto>>($"/api/transport/applications/{application.Id}?academicMediumId={mediumId}");
		reopened.Data!.GrNumber.ShouldBe(formattedGr);
		reopened.Data.ApplicationNumber.ShouldBeNull();
		reopened.Data.StandardIsIntended.ShouldBe(false);

		var suggestions = await GetAndReadAsync<Result<List<TransportSuggestedRouteDto>>>(
			$"/api/transport/applications/{application.Id}/suggested-routes?academicMediumId={mediumId}");
		suggestions.Data.ShouldNotBeNull();
		suggestions.Data!.ShouldContain(row => row.RouteId == route.Id && row.Stops.Any(stopRow => stopRow.StopId == stop.Id));

		var assigned = await AssignApplicationRouteStopAsync(mediumId, application.Id, route.Id, stop.Id);
		assigned.AssignedRouteId.ShouldBe(route.Id);
		assigned.AssignedStopId.ShouldBe(stop.Id);
		assigned.EstimatedFeeAmount.ShouldBeNull();

		var approved = await ChangeApplicationStatusAsync(
			mediumId,
			application.Id,
			TransportApplicationStatus.Approved,
			"Approved by transport desk");
		approved.Status.ShouldBe(TransportApplicationStatus.Approved);
		approved.MemberId.ShouldNotBeNull();

		var members = await GetAndReadAsync<Result<PagedResultDto<TransportMemberDto>>>(
			$"/api/transport/members?academicMediumId={mediumId}&memberType={(int)TransportMemberType.Student}&search={Uri.EscapeDataString(student.FirstName)}&pageNumber=1&pageSize=10");
		members.Data.ShouldNotBeNull();
		members.Data!.Items.ShouldContain(row =>
			row.SourceId == student.Id &&
			row.Status == TransportMemberStatus.Active &&
			row.CurrentRouteId == route.Id &&
			row.CurrentStopId == stop.Id);

		var member = members.Data.Items.Single(row => row.SourceId == student.Id);
		var assignments = await GetAndReadAsync<Result<PagedResultDto<TransportMemberRouteAssignmentDto>>>(
			$"/api/transport/members/{member.Id}/assignments?academicMediumId={mediumId}&pageNumber=1&pageSize=10");
		assignments.Data.ShouldNotBeNull();
		assignments.Data!.Items.ShouldContain(row => row.RouteId == route.Id && row.StopId == stop.Id && row.IsCurrent);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Transport_Applications_Should_Block_Duplicate_Pending_Applications()
	{
		var mediumId = Factory.SeededMediumId;
		var (studentId, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory, assignFeeStructure: false);
		var stop = (await CreateStopAsync(mediumId, UniqueName("Duplicate Stop"), "Passenger")).Data!;

		await CreateTransportApplicationAsync(
			mediumId,
			new CreateUpdateTransportApplicationDto
			{
				ApplicationType = TransportApplicationType.NewEnrollment,
				MemberType = TransportMemberType.Student,
				StudentId = studentId,
				RequestedStopId = stop.Id,
				PickupType = "Pickup"
			});

		var duplicate = await Client.PostAsJsonAsync(
			$"/api/transport/applications?academicMediumId={mediumId}",
			new CreateUpdateTransportApplicationDto
			{
				ApplicationType = TransportApplicationType.NewEnrollment,
				MemberType = TransportMemberType.Student,
				StudentId = studentId,
				RequestedStopId = stop.Id,
				PickupType = "Pickup"
			},
			JsonOptions);

		duplicate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Transport_Member_Candidates_Should_Return_Employees()
	{
		var mediumId = Factory.SeededMediumId;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "TransportPassengerEmployee");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);

		var candidates = await GetAndReadAsync<Result<PagedResultDto<TransportMemberCandidateDto>>>(
			$"/api/transport/member-candidates?academicMediumId={mediumId}&memberType={(int)TransportMemberType.Employee}&search={Uri.EscapeDataString(employee.FullName)}&pageNumber=1&pageSize=10");

		candidates.Data.ShouldNotBeNull();
		candidates.Data!.Items.ShouldContain(row =>
			row.SourceId == employee.Id &&
			row.MemberType == TransportMemberType.Employee &&
			row.Name == employee.FullName);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Stop_Change_Approval_Should_Close_Old_Assignment_And_Create_Current_Assignment()
	{
		var mediumId = Factory.SeededMediumId;
		var (studentId, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory, assignFeeStructure: false);
		var firstStop = (await CreateStopAsync(mediumId, UniqueName("Old Stop"), "Passenger")).Data!;
		var secondStop = (await CreateStopAsync(mediumId, UniqueName("New Stop"), "Passenger")).Data!;
		var firstRoute = (await CreateRouteAsync(mediumId, UniqueName("Old Route"))).Data!;
		var secondRoute = (await CreateRouteAsync(mediumId, UniqueName("New Route"))).Data!;
		await AssignRouteStopsAsync(mediumId, firstRoute.Id, firstStop.Id);
		await AssignRouteStopsAsync(mediumId, secondRoute.Id, secondStop.Id);

		var enrollment = await CreateTransportApplicationAsync(
			mediumId,
			new CreateUpdateTransportApplicationDto
			{
				ApplicationType = TransportApplicationType.NewEnrollment,
				MemberType = TransportMemberType.Student,
				StudentId = studentId,
				RequestedStopId = firstStop.Id,
				PickupType = "Pickup"
			});
		await AssignApplicationRouteStopAsync(mediumId, enrollment.Id, firstRoute.Id, firstStop.Id);
		var approvedEnrollment = await ChangeApplicationStatusAsync(mediumId, enrollment.Id, TransportApplicationStatus.Approved, "Initial approval");
		approvedEnrollment.MemberId.ShouldNotBeNull();

		var stopChange = await CreateTransportApplicationAsync(
			mediumId,
			new CreateUpdateTransportApplicationDto
			{
				ApplicationType = TransportApplicationType.StopChange,
				MemberType = TransportMemberType.Student,
				StudentId = studentId,
				MemberId = approvedEnrollment.MemberId,
				RequestedStopId = secondStop.Id,
				PickupType = "Pickup",
				Description = "Family moved"
			});
		await AssignApplicationRouteStopAsync(mediumId, stopChange.Id, secondRoute.Id, secondStop.Id);
		var approvedStopChange = await ChangeApplicationStatusAsync(mediumId, stopChange.Id, TransportApplicationStatus.Approved, "Stop changed");
		approvedStopChange.Status.ShouldBe(TransportApplicationStatus.Approved);

		var member = await GetAndReadAsync<Result<TransportMemberDto>>(
			$"/api/transport/members/{approvedEnrollment.MemberId}?academicMediumId={mediumId}");
		member.Data.ShouldNotBeNull();
		member.Data!.CurrentRouteId.ShouldBe(secondRoute.Id);
		member.Data.CurrentStopId.ShouldBe(secondStop.Id);

		var assignments = await GetAndReadAsync<Result<PagedResultDto<TransportMemberRouteAssignmentDto>>>(
			$"/api/transport/members/{approvedEnrollment.MemberId}/assignments?academicMediumId={mediumId}&pageNumber=1&pageSize=10");
		assignments.Data.ShouldNotBeNull();
		assignments.Data!.Items.Count.ShouldBe(2);
		assignments.Data.Items.Count(row => row.IsCurrent).ShouldBe(1);
		assignments.Data.Items.ShouldContain(row => row.RouteId == firstRoute.Id && row.EffectiveTo.HasValue);
		assignments.Data.Items.ShouldContain(row => row.RouteId == secondRoute.Id && row.IsCurrent);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Transport_Settings_Should_Support_Zone_Area_Configuration()
	{
		var mediumId = Factory.SeededMediumId;
		var zoneName = UniqueName("Transport Zone");

		var createdZoneResponse = await Client.PostAsJsonAsync(
			$"/api/transport/zones-areas?academicMediumId={mediumId}",
			new CreateUpdateTransportZoneAreaDto
			{
				Name = zoneName,
				Description = "Billing zone",
				IsActive = true
			},
			JsonOptions);

		createdZoneResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var createdZone = await createdZoneResponse.Content.ReadFromJsonAsync<Result<TransportZoneAreaDto>>(JsonOptions);
		createdZone.ShouldNotBeNull();
		createdZone!.Data.ShouldNotBeNull();
		createdZone.Data!.Name.ShouldBe(zoneName);

		var duplicateZone = await Client.PostAsJsonAsync(
			$"/api/transport/zones-areas?academicMediumId={mediumId}",
			new CreateUpdateTransportZoneAreaDto
			{
				Name = zoneName,
				IsActive = true
			},
			JsonOptions);
		duplicateZone.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var zoneList = await GetAndReadAsync<Result<List<TransportZoneAreaDto>>>(
			$"/api/transport/zones-areas?academicMediumId={mediumId}");
		zoneList.Data.ShouldNotBeNull();
		zoneList.Data!.ShouldContain(row => row.Id == createdZone.Data.Id);

		var updatedZoneResponse = await Client.PutAsJsonAsync(
			$"/api/transport/zones-areas/{createdZone.Data.Id}?academicMediumId={mediumId}",
			new CreateUpdateTransportZoneAreaDto
			{
				Name = $"{zoneName} Updated",
				Description = "Inactive billing zone",
				IsActive = false
			},
			JsonOptions);

		updatedZoneResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var updatedZone = await updatedZoneResponse.Content.ReadFromJsonAsync<Result<TransportZoneAreaDto>>(JsonOptions);
		updatedZone.ShouldNotBeNull();
		updatedZone!.Data.ShouldNotBeNull();
		updatedZone.Data!.IsActive.ShouldBeFalse();

		var deleteZoneResponse = await Client.DeleteAsync(
			$"/api/transport/zones-areas/{createdZone.Data.Id}?academicMediumId={mediumId}");
		deleteZoneResponse.StatusCode.ShouldBe(HttpStatusCode.NoContent);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Transport_Dashboard_Should_Return_Summary_Alerts_And_Share_Academic_Year()
	{
		var mediumId = Factory.SeededMediumId;
		var otherMediumId = await GetOtherMediumIdAsync(mediumId);
		var setup = await GetVehicleSetupAsync(mediumId);
		var stop = (await CreateStopAsync(mediumId, UniqueName("Dashboard Stop"), "Ops")).Data!;
		var assignedRoute = (await CreateRouteAsync(mediumId, UniqueName("Dashboard Assigned"))).Data!;
		var unassignedRoute = (await CreateRouteAsync(mediumId, UniqueName("Dashboard Open"))).Data!;
		await AssignRouteStopsAsync(mediumId, assignedRoute.Id, stop.Id);
		var vehicle = (await CreateVehicleAsync(mediumId, setup.VehicleTypeId, setup.FuelTypeId, UniqueRegistrationNo())).Data!;
		var driverEmployee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "DashboardDriver");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, driverEmployee.Id);
		var driver = (await CreateTransportStaffAsync(mediumId, driverEmployee.Id, TransportStaffRole.Driver, "DL-DASH-001")).Data!;

		var assignmentResponse = await Client.PostAsJsonAsync(
			$"/api/transport/routes/{assignedRoute.Id}/vehicle-assignment?academicMediumId={mediumId}",
			new AssignTransportRouteVehicleDto
			{
				VehicleId = vehicle.Id,
				DriverStaffId = driver.Id,
				EffectiveFrom = DateTime.UtcNow.Date,
				Remarks = "Dashboard regression assignment"
			},
			JsonOptions);
		assignmentResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var summary = await GetAndReadAsync<Result<TransportDashboardSummaryDto>>(
			$"/api/transport/dashboard/summary?academicMediumId={mediumId}&academicYearId={Factory.SeededAcademicYearId}");
		summary.Data.ShouldNotBeNull();
		summary.Data!.ActiveStops.ShouldBeGreaterThanOrEqualTo(1);
		summary.Data.ActiveRoutes.ShouldBeGreaterThanOrEqualTo(2);
		summary.Data.ActiveVehicles.ShouldBeGreaterThanOrEqualTo(1);
		summary.Data.AssignedRoutes.ShouldBeGreaterThanOrEqualTo(1);
		summary.Data.UnassignedRoutes.ShouldBeGreaterThanOrEqualTo(1);
		summary.Data.RouteCapacity.ShouldBeGreaterThanOrEqualTo(vehicle.SeatingCapacity);
		summary.Data.RouteCapacityUsage.ShouldContain(row => row.RouteId == assignedRoute.Id && row.HasVehicleAssignment);

		var alerts = await GetAndReadAsync<Result<PagedResultDto<TransportDashboardAlertDto>>>(
			$"/api/transport/dashboard/alerts?academicMediumId={mediumId}&academicYearId={Factory.SeededAcademicYearId}&category=Assignment&pageNumber=1&pageSize=20");
		alerts.Data.ShouldNotBeNull();
		alerts.Data!.Items.ShouldContain(row => row.EntityId == unassignedRoute.Id && row.Severity == "High");

		var sharedSummary = await GetAndReadAsync<Result<TransportDashboardSummaryDto>>(
			$"/api/transport/dashboard/summary?academicMediumId={otherMediumId}&academicYearId={Factory.SeededAcademicYearId}");
		sharedSummary.Data.ShouldNotBeNull();
		sharedSummary.Data!.RouteCapacityUsage.ShouldContain(row => row.RouteId == assignedRoute.Id);

		var overview = await GetAndReadAsync<Result<TransportDashboardOverviewDto>>(
			$"/api/transport/dashboard/overview?academicMediumId={mediumId}&academicYearId={Factory.SeededAcademicYearId}");
		overview.Data.ShouldNotBeNull();
		overview.Data!.Totals.Routes.ShouldBeGreaterThanOrEqualTo(2);
		overview.Data.Totals.ActiveVehicles.ShouldBeGreaterThanOrEqualTo(1);
		overview.Data.RouteCapacity.ShouldContain(row => row.RouteId == assignedRoute.Id);
		var sharedOverview = await GetAndReadAsync<Result<TransportDashboardOverviewDto>>(
			$"/api/transport/dashboard/overview?academicMediumId={otherMediumId}&academicYearId={Factory.SeededAcademicYearId}");
		sharedOverview.Data.ShouldNotBeNull();
		sharedOverview.Data!.RouteCapacity.ShouldContain(row => row.RouteId == assignedRoute.Id);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Transport_Reports_Should_Return_Catalog_Rows_Csv_And_Unsupported_State()
	{
		var mediumId = Factory.SeededMediumId;
		var stop = (await CreateStopAsync(mediumId, UniqueName("Report Stop"), "Reports")).Data!;
		var route = (await CreateRouteAsync(mediumId, UniqueName("Report Route"))).Data!;
		await AssignRouteStopsAsync(mediumId, route.Id, stop.Id);

		var catalog = await GetAndReadAsync<Result<List<TransportReportCatalogItemDto>>>(
			$"/api/transport/reports/catalog?academicMediumId={mediumId}");
		catalog.Data.ShouldNotBeNull();
		catalog.Data!.ShouldContain(row => row.Key == "route-master" && row.IsSupported);
		catalog.Data.ShouldContain(row => row.Key == "gps-tracking" && !row.IsSupported);

		var routeReport = await GetAndReadAsync<Result<TransportReportResultDto>>(
			$"/api/transport/reports/route-master?academicMediumId={mediumId}&academicYearId={Factory.SeededAcademicYearId}&pageNumber=1&pageSize=20");
		routeReport.Data.ShouldNotBeNull();
		routeReport.Data!.IsSupported.ShouldBeTrue();
		routeReport.Data.Columns.ShouldContain(column => column.Key == "routeCode");
		routeReport.Data.Items.Any(row =>
			row.TryGetValue("routeCode", out var routeCode) &&
			routeCode == route.RouteCode).ShouldBeTrue();

		var export = await Client.GetAsync(
			$"/api/transport/reports/route-master/export?academicMediumId={mediumId}&academicYearId={Factory.SeededAcademicYearId}&format=csv");
		export.StatusCode.ShouldBe(HttpStatusCode.OK);
		export.Content.Headers.ContentType!.MediaType.ShouldBe("text/csv");
		var csv = await export.Content.ReadAsStringAsync();
		csv.ShouldContain("Route Code");
		csv.ShouldContain(route.RouteCode);

		var unsupported = await GetAndReadAsync<Result<TransportReportResultDto>>(
			$"/api/transport/reports/gps-tracking?academicMediumId={mediumId}&academicYearId={Factory.SeededAcademicYearId}");
		unsupported.Data.ShouldNotBeNull();
		unsupported.Data!.IsSupported.ShouldBeFalse();
		unsupported.Data.Message.ShouldBe("This report depends on a future transport phase.");

		var invalidAiPlan = await Client.PostAsJsonAsync(
			"/api/transport/reports/ai/plan",
			new TransportAiReportPlanRequestDto
			{
				Prompt = "short",
				AcademicMediumId = mediumId,
				AcademicYearId = Factory.SeededAcademicYearId
			});
		invalidAiPlan.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	private async Task<(Guid Id, string FirstName)> CreateTransportPassengerAsync()
	{
		var (studentId, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory, assignFeeStructure: false);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var students = await services.GetRequiredService<IRepository<Student, Guid>>().GetQueryableAsync();
		var firstName = await students
			.Where(student => student.Id == studentId)
			.Select(student => student.FirstName)
			.SingleAsync();
		firstName.ShouldNotBeNullOrWhiteSpace();
		await uow.CompleteAsync();
		return (studentId, firstName!);
	}

	private async Task<string> LinkTransportPassengerAdmissionAsync(Guid studentId, string firstName)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var students = services.GetRequiredService<IStudentRepository>();
		var records = await students.GetQueryableWithoutAutoIncludesAsync();
		var student = await records.SingleAsync(row => row.Id == studentId);
		student.UpdateAcademicPlacement(Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId,
			Factory.SeededMediumStageId, null, null);
		await students.UpdateAsync(student);
		var now = DateTime.UtcNow;
		var key = Guid.NewGuid().ToString("N");
		var cycle = new AdmissionCycle(Guid.NewGuid(), tenantId, "Transport admission fixture", key,
			Factory.SeededAcademicYearId, now.AddDays(-1), now.AddDays(10));
		await services.GetRequiredService<IRepository<AdmissionCycle, Guid>>().InsertAsync(cycle, true);
		var offering = new AdmissionOffering(Guid.NewGuid(), tenantId, cycle.Id, null, Factory.SeededBoardId,
			Factory.SeededMediumId, Factory.SeededMediumStageId, Factory.SeededStandardId, key, true, null, null);
		await services.GetRequiredService<IRepository<AdmissionOffering, Guid>>().InsertAsync(offering, true);
		var family = new AdmissionFamily(Guid.NewGuid(), tenantId, key);
		await services.GetRequiredService<IRepository<AdmissionFamily, Guid>>().InsertAsync(family, true);
		var applicant = new AdmissionApplicant(Guid.NewGuid(), tenantId, family.Id, firstName, null, "Student", null, null, null, studentId);
		await services.GetRequiredService<IRepository<AdmissionApplicant, Guid>>().InsertAsync(applicant, true);
		var application = new AdmissionApplication(Guid.NewGuid(), tenantId, $"APP-{key}", applicant.Id, null,
			cycle.Id, offering.Id, Guid.NewGuid(), Guid.NewGuid());
		var applications = services.GetRequiredService<IRepository<AdmissionApplication, Guid>>();
		await applications.InsertAsync(application, true);
		var onboarding = new StudentOnboardingCase(Guid.NewGuid(), tenantId, application.Id, applicant.Id, studentId,
			offering.Id, Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId,
			Factory.SeededMediumStageId, Factory.SeededStandardId, key, null, now.AddDays(7));
		await services.GetRequiredService<IRepository<StudentOnboardingCase, Guid>>().InsertAsync(onboarding, true);
		application.Submit();
		application.Approve(null, null);
		application.FinalizeApprovedAdmission(studentId, onboarding.Id, now);
		await applications.UpdateAsync(application);
		await uow.CompleteAsync();
		return application.ApplicationNumber;
	}

	private async Task AssignRouteStopsAsync(Guid mediumId, Guid routeId, params Guid[] stopIds)
	{
		var response = await Client.PostAsJsonAsync(
			$"/api/transport/routes/{routeId}/stops?academicMediumId={mediumId}",
			new AssignTransportRouteStopsDto
			{
				Stops = stopIds
					.Select((stopId, index) => new TransportRouteStopInputDto
					{
						StopId = stopId,
						Order = index + 1,
						ExpectedArrivalTime = DateTimeOffset.UtcNow.Date.AddHours(7).AddMinutes(10 + (index * 10)),
						ExpectedDepartureTime = DateTimeOffset.UtcNow.Date.AddHours(7).AddMinutes(15 + (index * 10))
					})
					.ToList()
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	private async Task<TransportApplicationDto> CreateTransportApplicationAsync(
		Guid mediumId,
		CreateUpdateTransportApplicationDto input)
	{
		var response = await Client.PostAsJsonAsync(
			$"/api/transport/applications?academicMediumId={mediumId}",
			input,
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<Result<TransportApplicationDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body!.Data.ShouldNotBeNull();
		return body.Data!;
	}

	private async Task<TransportApplicationDto> AssignApplicationRouteStopAsync(Guid mediumId, Guid applicationId, Guid routeId, Guid stopId)
	{
		var response = await Client.PutAsJsonAsync(
			$"/api/transport/applications/{applicationId}/route-stop?academicMediumId={mediumId}",
			new AssignTransportApplicationRouteStopDto
			{
				RouteId = routeId,
				StopId = stopId
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<Result<TransportApplicationDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body!.Data.ShouldNotBeNull();
		return body.Data!;
	}

	private async Task<TransportApplicationDto> ChangeApplicationStatusAsync(
		Guid mediumId,
		Guid applicationId,
		TransportApplicationStatus status,
		string remarks,
		DateTime? effectiveDate = null)
	{
		var response = await Client.PutAsJsonAsync(
			$"/api/transport/applications/{applicationId}/status?academicMediumId={mediumId}",
			new ChangeTransportApplicationStatusDto
			{
				Status = status,
				EffectiveDate = effectiveDate,
				Remarks = remarks
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<Result<TransportApplicationDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body!.Data.ShouldNotBeNull();
		return body.Data!;
	}

	private Task<Guid> CreateChargeCategoryAsync(bool isApprovalRequired = true) =>
		ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired, Factory.SeededAcademicYearId);

	private async Task<TransportMemberDto> CreateApprovedTransportMemberAsync(
		Guid mediumId,
		TransportMemberType memberType,
		Guid sourceId,
		Guid routeId,
		Guid stopId,
		DateTime effectiveDate)
	{
		var application = await CreateTransportApplicationAsync(
			mediumId,
			new CreateUpdateTransportApplicationDto
			{
				ApplicationType = TransportApplicationType.NewEnrollment,
				MemberType = memberType,
				StudentId = memberType == TransportMemberType.Student ? sourceId : (Guid?)null,
				EmployeeId = memberType == TransportMemberType.Employee ? sourceId : (Guid?)null,
				RequestedStopId = stopId,
				PickupType = "Pickup",
				Description = "Transport billing regression enrollment"
			});
		await AssignApplicationRouteStopAsync(mediumId, application.Id, routeId, stopId);
		var approved = await ChangeApplicationStatusAsync(
			mediumId,
			application.Id,
			TransportApplicationStatus.Approved,
			"Approved for transport billing regression",
			effectiveDate);
		approved.MemberId.ShouldNotBeNull();

		var member = await GetAndReadAsync<Result<TransportMemberDto>>(
			$"/api/transport/members/{approved.MemberId}?academicMediumId={mediumId}");
		member.Data.ShouldNotBeNull();
		return member.Data!;
	}

	private async Task MoveRegistrationToEnrolledAsync(Guid studentId)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var studentRepository = scope.ServiceProvider.GetRequiredService<IStudentRepository>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var student = await studentRepository.GetInquiryForUpdateAsync(studentId)
			              ?? throw new InvalidOperationException($"Student not found: {studentId}");
			student.MoveToAdmission();
			student.AssignDivision(Factory.SeededDivisionId);
			student.ApproveAdmission();

			await studentRepository.UpdateAsync(student);
			await uow.CompleteAsync();
		}
	}

	private async Task<Result<TransportStopDto>> CreateStopAsync(Guid mediumId, string stopName, string zone)
	{
		var response = await Client.PostAsJsonAsync(
			$"/api/transport/stops?academicMediumId={mediumId}",
			new CreateUpdateTransportStopDto
			{
				StopName = stopName,
				Landmark = "Main Road",
				ZoneId = zone,
				Amount = 250,
				ApproxKmFromSchool = 3.5m,
				PinCode = "395007"
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<Result<TransportStopDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body!.Data.ShouldNotBeNull();
		return body;
	}

	private async Task<Result<TransportRouteDto>> CreateRouteAsync(Guid mediumId, string routeName)
	{
		var response = await Client.PostAsJsonAsync(
			$"/api/transport/routes?academicMediumId={mediumId}",
			new CreateUpdateTransportRouteDto
			{
				RouteName = routeName,
				RouteCode = $"TR{Guid.NewGuid():N}"[..10].ToUpperInvariant(),
				RouteType = "pickup",
				Distance = 8.5m,
				StartPoint = "Campus",
				EndPoint = "City Center",
				PickupSchedule = new TransportScheduleDto
				{
					StartTime = DateTimeOffset.UtcNow.Date.AddHours(7),
					EndTime = DateTimeOffset.UtcNow.Date.AddHours(8)
				}
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<Result<TransportRouteDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body!.Data.ShouldNotBeNull();
		return body;
	}

	// Creates its own types because the shared year may hold none after the settings deletion tests.
	private async Task<(Guid VehicleTypeId, Guid FuelTypeId)> GetVehicleSetupAsync(Guid mediumId)
	{
		var vehicleType = await PostAndReadAsync<Result<TransportVehicleTypeDto>>(
			$"/api/transport/vehicle-types?academicMediumId={mediumId}",
			new CreateUpdateTransportVehicleTypeDto { Name = UniqueName("Vehicle type") });
		var fuelType = await PostAndReadAsync<Result<TransportFuelTypeDto>>(
			$"/api/transport/fuel-types?academicMediumId={mediumId}",
			new CreateUpdateTransportFuelTypeDto { Name = UniqueName("Fuel type") });

		vehicleType.Data.ShouldNotBeNull();
		fuelType.Data.ShouldNotBeNull();
		return (vehicleType.Data!.Id, fuelType.Data!.Id);
	}

	private async Task<Result<TransportVehicleDto>> CreateVehicleAsync(Guid mediumId, Guid vehicleTypeId, Guid fuelTypeId, string registrationNo)
	{
		var response = await Client.PostAsJsonAsync(
			$"/api/transport/vehicles?academicMediumId={mediumId}",
			BuildVehicleInput(vehicleTypeId, fuelTypeId, registrationNo),
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<Result<TransportVehicleDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body!.Data.ShouldNotBeNull();
		return body;
	}

	private async Task<Result<TransportStaffDto>> CreateTransportStaffAsync(
		Guid mediumId,
		Guid employeeId,
		TransportStaffRole role,
		string? licenseNo = null)
	{
		var response = await Client.PostAsJsonAsync(
			$"/api/transport/staff?academicMediumId={mediumId}",
			new CreateUpdateTransportStaffDto
			{
				EmployeeId = employeeId,
				Role = role,
				LicenseNo = role == TransportStaffRole.Driver ? licenseNo ?? $"DL-{Guid.NewGuid():N}"[..12].ToUpperInvariant() : licenseNo,
				LicenseExpiryDate = role == TransportStaffRole.Driver ? DateTime.UtcNow.Date.AddYears(3) : null,
				ExperienceYears = role == TransportStaffRole.Driver ? 5 : 2,
				Remarks = "Transport API regression staff"
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<Result<TransportStaffDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body!.Data.ShouldNotBeNull();
		return body;
	}

	private static CreateUpdateTransportVehicleDto BuildVehicleInput(Guid vehicleTypeId, Guid fuelTypeId, string registrationNo) => new()
	{
		RegistrationNo = registrationNo,
		VehicleNo = registrationNo.Replace("-", string.Empty, StringComparison.OrdinalIgnoreCase),
		VehicleName = "Fleet vehicle",
		VehicleTypeId = vehicleTypeId,
		VehicleCompany = "Tata",
		Model = "Starbus",
		YearOfManufacture = "2024",
		SeatingCapacity = 40,
		VehicleColor = "Yellow",
		SchoolAssignedNo = registrationNo,
		Owner = "School",
		FuelTypeId = fuelTypeId,
		IsAc = false,
		Description = "Transport API regression vehicle"
	};

	private static MultipartFormDataContent BuildDocumentUpload(Guid requiredDocumentId, string fileName, byte[] bytes, string contentType)
	{
		var content = new MultipartFormDataContent();
		content.Add(new StringContent(requiredDocumentId.ToString()), "requiredDocumentId");
		content.Add(new StringContent(fileName), "fileName");
		var fileContent = new ByteArrayContent(bytes);
		fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
		content.Add(fileContent, "file", fileName);
		return content;
	}

	private static MultipartFormDataContent BuildMaintenanceUpload(string serviceType, DateTime serviceDate, byte[] photoBytes)
	{
		var content = new MultipartFormDataContent();
		content.Add(new StringContent(serviceType), "serviceType");
		content.Add(new StringContent(serviceDate.ToString("O")), "serviceDate");
		content.Add(new StringContent(serviceDate.AddMonths(6).ToString("O")), "nextServiceDate");
		content.Add(new StringContent("1200"), "cost");
		content.Add(new StringContent("Campus Garage"), "provider");
		content.Add(new StringContent("Routine service"), "notes");
		var photoContent = new ByteArrayContent(photoBytes);
		photoContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
		content.Add(photoContent, "photos", "maintenance.png");
		return content;
	}

	private async Task<Guid> GetOtherMediumIdAsync(Guid currentMediumId)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var repository = scope.ServiceProvider.GetRequiredService<IRepository<EducationMedium, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var query = await repository.GetQueryableAsync();
			var boards = await scope.ServiceProvider.GetRequiredService<IRepository<EducationBoard, Guid>>().GetQueryableAsync();
			var otherMedium = await (from medium in query join board in boards on medium.EducationBoardId equals board.Id
				where medium.Id != currentMediumId && board.AcademicYearId == Factory.SeededAcademicYearId select medium).FirstOrDefaultAsync();
			if (otherMedium == null)
			{
				otherMedium = await scope.ServiceProvider.GetRequiredService<EducationMediumManager>()
					.CreateAsync(Factory.SeededBoardId, UniqueName("Transport Medium"));
				await repository.InsertAsync(otherMedium, autoSave: true);
			}
			await uow.CompleteAsync();
			return otherMedium!.Id;
		}
	}

	private async Task<Guid> CreateOtherTransportYearAsync()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync(UniqueName("Transport Year"),
			new DateTime(2035, 6, 1), new DateTime(2036, 5, 31));
		await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year);
		await uow.CompleteAsync();
		return year.Id;
	}

	private static string UniqueName(string prefix)
	{
		return $"{prefix} {Guid.NewGuid():N}"[..30];
	}

	private static string UniqueRegistrationNo()
	{
		return $"GJ05{Guid.NewGuid():N}"[..12].ToUpperInvariant();
	}
}
