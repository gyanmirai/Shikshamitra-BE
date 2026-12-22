using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Performance;
using ShikshaMitra.Common.Responses;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

[Collection(ApiTestCollection.Name)]
public sealed class TransportVehicleDefaultsPostgresApi_Tests
{
	[AcademicPerformancePostgresFact]
	public async Task Deleted_settings_names_are_reusable_but_existing_inactive_names_are_reserved()
	{
		await using var factory = new AcademicPerformancePostgresTestFactory();
		using var client = factory.CreateClient();
		foreach (var (resource, code) in new[]
		{
			("vehicle-types", TransportErrorCodes.VehicleTypeAlreadyExists),
			("required-vehicle-documents", TransportErrorCodes.RequiredVehicleDocumentAlreadyExists),
			("servicing-types", TransportErrorCodes.ServiceTypeAlreadyExists),
			("fuel-types", TransportErrorCodes.FuelTypeAlreadyExists),
			("zones-areas", TransportErrorCodes.ZoneAreaAlreadyExists)
		})
		{
			var scope = $"?academicYearId={factory.SeededAcademicYearId}";
			var path = $"/api/transport/{resource}";
			var body = new { name = "Reuse test", maxSizeMb = 5, acceptedFormats = new[] { 0 }, isActive = false };
			using var created = await client.PostAsJsonAsync(path + scope, body);
			created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
			var originalId = (await created.Content.ReadFromJsonAsync<Result<JsonElement>>())!.Data.GetProperty("id").GetGuid();
			using var duplicate = await client.PostAsJsonAsync(path + scope, new { name = "  reuse TEST  ", body.maxSizeMb, body.acceptedFormats, isActive = true });
			duplicate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			var problem = await duplicate.Content.ReadFromJsonAsync<JsonElement>();
			problem.GetProperty("errorCode").GetString().ShouldBe(code);
			problem.GetProperty("detail").GetString()!.ShouldContain("already exists");
			using var deleted = await client.DeleteAsync($"{path}/{originalId}{scope}");
			deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync());
			var activeBody = new { body.name, body.maxSizeMb, body.acceptedFormats, isActive = true };
			using var recreated = await client.PostAsJsonAsync(path + scope, activeBody);
			recreated.StatusCode.ShouldBe(HttpStatusCode.OK, await recreated.Content.ReadAsStringAsync());
			var recreatedId = (await recreated.Content.ReadFromJsonAsync<Result<JsonElement>>())!.Data.GetProperty("id").GetGuid();
			recreatedId.ShouldNotBe(originalId);
			using var activeDuplicate = await client.PostAsJsonAsync(path + scope, activeBody);
			activeDuplicate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			(await activeDuplicate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().ShouldBe(code);
			using var cleanup = await client.DeleteAsync($"{path}/{recreatedId}{scope}");
			cleanup.StatusCode.ShouldBe(HttpStatusCode.NoContent, await cleanup.Content.ReadAsStringAsync());
		}
	}

	[AcademicPerformancePostgresFact]
	public async Task First_settings_reads_create_year_defaults_in_a_transaction()
	{
		await using var factory = new AcademicPerformancePostgresTestFactory();
		using var client = factory.CreateClient();

		foreach (var (setting, count) in new[] { ("vehicle-types", 3), ("fuel-types", 4), ("servicing-types", 5) })
		{
			var resource = $"/api/transport/{setting}/options";
			var results = await Task.WhenAll(
				ReadOptionsAsync<TransportOptionDto>(client, $"{resource}?academicMediumId={factory.SeededMediumId}"),
				ReadOptionsAsync<TransportOptionDto>(client, $"{resource}?academicYearId={factory.SeededAcademicYearId}"));
			results[0].Count.ShouldBe(count);
			results[1].Select(x => x.Id).ShouldBe(results[0].Select(x => x.Id), ignoreOrder: true);
		}

		const string documents = "/api/transport/required-vehicle-documents";
		var requiredDocuments = await Task.WhenAll(
			ReadOptionsAsync<TransportRequiredVehicleDocumentDto>(client, $"{documents}?academicMediumId={factory.SeededMediumId}"),
			ReadOptionsAsync<TransportRequiredVehicleDocumentDto>(client, $"{documents}?academicYearId={factory.SeededAcademicYearId}"));
		requiredDocuments[0].Count.ShouldBe(5);
		requiredDocuments[1].Select(x => x.Id).ShouldBe(requiredDocuments[0].Select(x => x.Id), ignoreOrder: true);
	}

	private static async Task<List<T>> ReadOptionsAsync<T>(HttpClient client, string path)
	{
		using var response = await client.GetAsync(path);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<Result<List<T>>>())!.Data!;
	}
}
