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
	public async Task Vehicle_Registration_Reuses_Providers_Only_Within_The_Academic_Medium()
	{
		var mediumId = Factory.SeededMediumId;
		var anotherMediumId = await GetOtherMediumIdAsync(mediumId);
		var setup = await GetVehicleSetupAsync(mediumId);
		var prefix = UniqueName("Provider");
		var input = RegistrationInput(setup);
		input.TransportProviderName = $"  {prefix}   Express  ";
		input.RegisteredOwnerName = "  Registered owner  ";
		input.VehicleNo = "FLEET 12";
		input.SchoolAssignedNo = "SCHOOL 34";

		var created = (await PostAndReadAsync<Result<TransportVehicleDto>>(VehicleRegistrationPath(mediumId), input)).Data!;
		created.OwnershipType.ShouldBe("ThirdParty");
		created.TransportProviderId.ShouldNotBeNull();
		created.TransportProviderName.ShouldBe($"{prefix} Express");
		created.RegisteredOwnerName.ShouldBe("Registered owner");
		created.Owner.ShouldBe("Registered owner");
		created.VehicleNo.ShouldBe("FLEET 12");
		created.SchoolAssignedNo.ShouldBe("SCHOOL 34");

		var duplicateRegistration = await Client.PostAsJsonAsync(VehicleRegistrationPath(mediumId), new
		{
			input.RegistrationNo, input.VehicleNo, input.VehicleTypeId, input.FuelTypeId, input.SeatingCapacity,
			input.OwnershipType, transportProviderName = $"{prefix} Rejected"
		}, JsonOptions);
		duplicateRegistration.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var error = await duplicateRegistration.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		error.GetProperty("errorCode").GetString().ShouldBe(TransportErrorCodes.VehicleAlreadyExists);

		var second = RegistrationInput(setup);
		second.TransportProviderName = $"{prefix.ToUpperInvariant()}\tEXPRESS";
		var reused = (await PostAndReadAsync<Result<TransportVehicleDto>>(VehicleRegistrationPath(mediumId), second)).Data!;
		reused.TransportProviderId.ShouldBe(created.TransportProviderId);
		reused.TransportProviderName.ShouldBe(created.TransportProviderName);
		reused.Owner.ShouldBe(created.TransportProviderName);

		var third = RegistrationInput(setup);
		third.TransportProviderName = $"{prefix} Zonal";
		await PostAndReadAsync<Result<TransportVehicleDto>>(VehicleRegistrationPath(mediumId), third);
		var pageOne = await GetAndReadAsync<Result<PagedResultDto<TransportProviderDto>>>(ProviderLookupPath(mediumId, prefix, 1));
		var pageTwo = await GetAndReadAsync<Result<PagedResultDto<TransportProviderDto>>>(ProviderLookupPath(mediumId, prefix, 2));
		pageOne.Data!.TotalCount.ShouldBe(2);
		pageOne.Data.Items.Single().Id.ShouldBe(created.TransportProviderId!.Value);
		pageTwo.Data!.Items.Single().Name.ShouldBe(third.TransportProviderName);

		var isolated = await GetAndReadAsync<Result<PagedResultDto<TransportProviderDto>>>(ProviderLookupPath(anotherMediumId, prefix));
		isolated.Data!.TotalCount.ShouldBe(0);
		var otherMediumInput = RegistrationInput(await GetVehicleSetupAsync(anotherMediumId));
		otherMediumInput.TransportProviderName = input.TransportProviderName;
		var separateProvider = (await PostAndReadAsync<Result<TransportVehicleDto>>(VehicleRegistrationPath(anotherMediumId), otherMediumInput)).Data!;
		separateProvider.TransportProviderId.ShouldNotBe(created.TransportProviderId);
		separateProvider.TransportProviderName.ShouldBe(created.TransportProviderName);

		var list = await GetAndReadAsync<Result<PagedResultDto<TransportVehicleDto>>>(
			$"{VehicleRegistrationPath(mediumId)}&search={input.RegistrationNo}");
		list.Data!.Items.Single().TransportProviderName.ShouldBe(created.TransportProviderName);

		var legacyUpdate = BuildVehicleInput(setup.VehicleTypeId, setup.FuelTypeId, created.RegistrationNo);
		legacyUpdate.Owner = null;
		using var edit = await Client.PutAsJsonAsync($"/api/transport/vehicles/{created.Id}?academicMediumId={mediumId}", legacyUpdate, JsonOptions);
		edit.StatusCode.ShouldBe(HttpStatusCode.OK);
		var detail = await GetAndReadAsync<Result<TransportVehicleDto>>($"/api/transport/vehicles/{created.Id}?academicMediumId={mediumId}");
		detail.Data!.TransportProviderId.ShouldBe(created.TransportProviderId);
		detail.Data.OwnershipType.ShouldBe(created.OwnershipType);
		detail.Data.RegisteredOwnerName.ShouldBe(created.RegisteredOwnerName);
		detail.Data.Owner.ShouldBe(created.Owner);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicle_Registration_Keeps_School_Owned_And_Legacy_Vehicles_Without_Providers()
	{
		var mediumId = Factory.SeededMediumId;
		var setup = await GetVehicleSetupAsync(mediumId);
		var input = RegistrationInput(setup);
		input.OwnershipType = "SchoolOwned";
		input.TransportProviderName = UniqueName("Ignored Provider");
		input.RegisteredOwnerName = "Named on registration";

		var schoolOwned = (await PostAndReadAsync<Result<TransportVehicleDto>>(VehicleRegistrationPath(mediumId), input)).Data!;
		schoolOwned.OwnershipType.ShouldBe("SchoolOwned");
		schoolOwned.RegisteredOwnerName.ShouldBe(input.RegisteredOwnerName);
		schoolOwned.Owner.ShouldNotBeNullOrWhiteSpace();
		schoolOwned.TransportProviderName.ShouldBeNull();
		schoolOwned.TransportProviderId.ShouldBeNull();
		var providers = await GetAndReadAsync<Result<PagedResultDto<TransportProviderDto>>>(ProviderLookupPath(mediumId, input.TransportProviderName));
		providers.Data!.TotalCount.ShouldBe(0);

		var legacy = (await CreateVehicleAsync(mediumId, setup.VehicleTypeId, setup.FuelTypeId, UniqueRegistrationNo())).Data!;
		legacy.OwnershipType.ShouldBeNull();
		legacy.TransportProviderId.ShouldBeNull();
		legacy.RegisteredOwnerName.ShouldBeNull();
		legacy.Owner.ShouldBe("School");
	}

	[Theory]
	[InlineData("RegistrationNo")]
	[InlineData("VehicleNo")]
	[InlineData("VehicleTypeId")]
	[InlineData("FuelTypeId")]
	[InlineData("SeatingCapacity")]
	[InlineData("OwnershipType")]
	[InlineData("TransportProviderName")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicle_Registration_Rejects_Invalid_Required_Fields(string field)
	{
		var mediumId = Factory.SeededMediumId;
		var input = RegistrationInput(await GetVehicleSetupAsync(mediumId));
		input.TransportProviderName = UniqueName("Rejected provider");
		switch (field)
		{
			case "RegistrationNo": input.RegistrationNo = " "; break;
			case "VehicleNo": input.VehicleNo = " "; break;
			case "VehicleTypeId": input.VehicleTypeId = Guid.Empty; break;
			case "FuelTypeId": input.FuelTypeId = Guid.Empty; break;
			case "SeatingCapacity": input.SeatingCapacity = 101; break;
			case "OwnershipType": input.OwnershipType = "Invalid"; break;
			case "TransportProviderName": input.TransportProviderName = " "; break;
		}

		var invalid = await Client.PostAsJsonAsync(VehicleRegistrationPath(mediumId), input, JsonOptions);
		invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var error = await invalid.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		error.GetProperty("errors").EnumerateObject().ShouldContain(x => x.Name.EndsWith(field, StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Vehicle_Registration_And_Lookup_Require_Menu_And_Add_Permissions()
	{
		var mediumId = Factory.SeededMediumId;
		var input = RegistrationInput(await GetVehicleSetupAsync(mediumId));
		input.OwnershipType = "SchoolOwned";
		const string menu = ShikshaMitraSubModulePermissions.VehicleManagement;
		const string add = ShikshaMitraSubmodulePermissions.Transport.VehicleManagement.Add;
		foreach (var permission in new[] { menu, add })
		{
			using var reader = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
			reader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, permission);
			(await reader.GetAsync(ProviderLookupPath(mediumId, "Fleet"))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			(await reader.PostAsJsonAsync(VehicleRegistrationPath(mediumId), input, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}

		using var writer = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		writer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{menu},{add}");
		(await writer.GetAsync(ProviderLookupPath(mediumId, "Fleet"))).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await writer.PostAsJsonAsync(VehicleRegistrationPath(mediumId), input, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	private static RegisterTransportVehicleDto RegistrationInput((Guid VehicleTypeId, Guid FuelTypeId) setup) => new()
	{
		RegistrationNo = UniqueRegistrationNo(),
		VehicleNo = "FLEET-01",
		OwnershipType = "ThirdParty",
		VehicleTypeId = setup.VehicleTypeId,
		FuelTypeId = setup.FuelTypeId,
		SeatingCapacity = 16
	};

	private static string VehicleRegistrationPath(Guid mediumId) => $"/api/transport/vehicles?academicMediumId={mediumId}";

	private static string ProviderLookupPath(Guid mediumId, string search, int page = 1) =>
		$"/api/transport/vehicles/transport-providers?academicMediumId={mediumId}&search={Uri.EscapeDataString(search)}&pageNumber={page}&pageSize=1";
}
