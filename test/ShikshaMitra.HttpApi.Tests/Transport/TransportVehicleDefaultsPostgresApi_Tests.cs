using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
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
