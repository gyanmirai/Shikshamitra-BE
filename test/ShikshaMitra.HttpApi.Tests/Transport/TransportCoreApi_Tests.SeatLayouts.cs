using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Seat_layout_templates_and_vehicle_versions_have_independent_capacity()
	{
		var mediumId = Factory.SeededMediumId;
		var setup = await GetVehicleSetupAsync(mediumId);
		var definition = new TransportSeatLayoutDefinition(6, 2, 2, "RowLetter", "Right", "Left", 5, []);
		var body = new SaveTransportSeatLayoutDto
		{
			Name = UniqueName("Minibus seats"),
			VehicleTypeId = setup.VehicleTypeId,
			Definition = definition
		};
		var path = $"/api/transport/seat-layouts?academicMediumId={mediumId}";
		var template = (await PostAndReadAsync<Result<TransportSeatLayoutDto>>(path, body)).Data!;
		template.Definition.PhysicalCapacity.ShouldBe(25);
		var options = await GetAndReadAsync<Result<TransportSeatLayoutDto[]>>(
			$"/api/transport/seat-layouts/options?academicMediumId={mediumId}&vehicleTypeId={setup.VehicleTypeId}");
		options.Data!.ShouldContain(row => row.Id == template.Id);
		var duplicate = await Client.PostAsJsonAsync(path, body, JsonOptions);
		duplicate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var input = RegistrationInput(setup);
		input.OwnershipType = "SchoolOwned";
		input.SeatingCapacity = 24;
		input.SeatLayout = new VehicleSeatLayoutSelectionDto
		{
			TemplateId = template.Id, TemplateConcurrencyStamp = template.ConcurrencyStamp, Definition = definition
		};
		var invalid = await Client.PostAsJsonAsync(VehicleRegistrationPath(mediumId), input, JsonOptions);
		invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await invalid.Content.ReadAsStringAsync());
		var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		problem.GetProperty("errorCode").GetString().ShouldBe(TransportErrorCodes.SeatLayoutCapacityMismatch, problem.GetRawText());
		input.SeatingCapacity = 25;
		var registration = await Client.PostAsJsonAsync(VehicleRegistrationPath(mediumId), input, JsonOptions);
		registration.StatusCode.ShouldBe(HttpStatusCode.OK, await registration.Content.ReadAsStringAsync());
		var vehicle = (await registration.Content.ReadFromJsonAsync<Result<TransportVehicleDto>>(JsonOptions))!.Data!;
		vehicle.SeatLayout.ShouldNotBeNull();
		vehicle.SeatLayout!.Version.ShouldBe(1);
		vehicle.SeatLayout.Definition.PhysicalCapacity.ShouldBe(25);

		body.ConcurrencyStamp = template.ConcurrencyStamp;
		body.Definition = definition with { LastRowSeats = null };
		var updated = await Client.PutAsJsonAsync($"/api/transport/seat-layouts/{template.Id}?academicMediumId={mediumId}", body, JsonOptions);
		updated.StatusCode.ShouldBe(HttpStatusCode.OK);
		var vehiclePath = $"/api/transport/vehicles/{vehicle.Id}?academicMediumId={mediumId}";
		var reopened = (await GetAndReadAsync<Result<TransportVehicleDto>>(vehiclePath)).Data!;
		reopened.SeatLayout!.Definition.PhysicalCapacity.ShouldBe(25);

		input.SeatLayout.TemplateConcurrencyStamp = null;
		input.SeatLayout.ExpectedVersion = 1;
		input.SeatLayout.Definition = definition with { Overrides = [new(6, 5, "Unavailable")] };
		var customized = await Client.PutAsJsonAsync(vehiclePath, input, JsonOptions);
		customized.StatusCode.ShouldBe(HttpStatusCode.OK, await customized.Content.ReadAsStringAsync());
		var customizedDto = (await customized.Content.ReadFromJsonAsync<Result<TransportVehicleDto>>(JsonOptions))!.Data!;
		customizedDto.SeatLayout!.Version.ShouldBe(2);
		customizedDto.SeatLayout.Definition.UsableCapacity.ShouldBe(24);
		var stale = await Client.PutAsJsonAsync(vehiclePath, input, JsonOptions);
		stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
	}
}
