using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Finance.Fees.Settings.ConcessionType.Dtos;
using Shouldly;

namespace ShikshaMitra.Finance.Fees.Settings;

public sealed partial class FeeSettingsPerformanceApi_Tests
{
	[FeeSettingsPerformanceFact]
	public async Task Concession_type_routes_meet_the_local_PostgreSQL_first_request_and_p95_target()
	{
		var seeded = await SeedAsync();
		var year = Factory.SeededAcademicYearId;
		const string listRoute = "/api/{academicYearId}/concession-types";
		const string detailRoute = Concessions + "/{concessionTypeId:guid}";
		var listUrl = $"/api/{year}/concession-types?includeInactive=true";
		output.WriteLine($"PostgreSQL TestServer, synthetic authentication, host initialization and academic seed={factory.ColdHostMilliseconds:F1}ms");
		output.WriteLine("32 seeded concession types; 21 created with two document definitions and four formats each. First per-route request and 20 warm samples.");
		using var control = await Client.GetAsync($"{Charges}?academicYearId={year}&pageSize=1");
		control.IsSuccessStatusCode.ShouldBeTrue();

		Task ReadConcession(string route, Func<int, string> url, Func<HttpStatusCode, string, bool> expected, string? scenario = null) =>
			MeasurePrepared(HttpMethod.Get, route, i => Task.FromResult(Request(HttpMethod.Get, url(i))), ReadConcurrency,
				scenario, expected, requireFirstUnderTarget: true);
		await ReadConcession(listRoute, _ => $"{listUrl}&skipCount=0&maxResultCount=10", (status, body) =>
			ConcessionData(status, body) is { } data && data.GetProperty("totalCount").GetInt32() == 32 &&
			data.GetProperty("items").GetArrayLength() == 10, "initial page");

		await MeasurePrepared(HttpMethod.Post, listRoute, i => Task.FromResult(Request(HttpMethod.Post,
			$"/api/{year}/concession-types", ConcessionInput(i))), expected: ConcessionSuccess,
			requireFirstUnderTarget: true);
		await ReadConcession(listRoute, _ => $"{listUrl}&maxResultCount=1000", (status, body) =>
			ConcessionData(status, body) is { } data && data.GetProperty("totalCount").GetInt32() == 32 + Samples + 1 &&
			data.GetProperty("items").GetArrayLength() == 32 + Samples + 1, "full list");

		var fullList = await GetAndReadAsync<JsonElement>($"{listUrl}&maxResultCount=1000");
		var ids = fullList.GetProperty("data").GetProperty("items").EnumerateArray()
			.Where(item => item.GetProperty("name").GetString()!.StartsWith("New concession benchmark", StringComparison.Ordinal))
			.OrderBy(item => item.GetProperty("name").GetString(), StringComparer.Ordinal)
			.Select(item => item.GetProperty("id").GetGuid()).ToArray();
		ids.Length.ShouldBe(Samples + 1);
		await ReadConcession(detailRoute, i => $"{Concessions}/{ids[i]}", (status, body) =>
			ConcessionData(status, body) is { } data && data.GetProperty("isActive").GetBoolean() &&
			data.GetProperty("documents").GetArrayLength() == 2);
		await ReadConcession(Concessions + "/document-defaults", _ => Concessions + "/document-defaults",
			(status, body) => ConcessionData(status, body) is { } data && data.GetProperty("defaultMaxFileSizeBytes").GetInt64() > 0);

		Task ChangeStatus(bool active) => MeasurePrepared(HttpMethod.Patch, detailRoute + "/status", async i =>
		{
			var id = ids[i];
			var current = (await GetAndReadAsync<JsonElement>($"{Concessions}/{id}")).GetProperty("data");
			return Request(HttpMethod.Patch, $"{Concessions}/{id}/status", new ConcessionTypeStatusUpdateRequest
			{
				IsActive = active,
				DeactivationReason = active ? null : "Synthetic benchmark archive",
				ConcurrencyStamp = current.GetProperty("concurrencyStamp").GetString()
			});
		}, scenario: active ? "activate" : "deactivate", expected: (status, body) =>
			ConcessionData(status, body) is { } data && data.GetProperty("isActive").GetBoolean() == active,
			requireFirstUnderTarget: true);
		await ChangeStatus(false);
		await ChangeStatus(true);
		await ReadConcession(detailRoute + "/versions", i => $"{Concessions}/{ids[i]}/versions?skipCount=0&maxResultCount=50", (status, body) =>
		{
			if (ConcessionData(status, body) is not { } data || data.GetProperty("totalCount").GetInt32() < 3)
				return false;
			var items = data.GetProperty("items").EnumerateArray().ToArray();
			return items.Any(item => item.GetProperty("changeAction").GetString() == "created" &&
				item.GetProperty("changedFields").EnumerateArray().Any(field => field.GetProperty("fieldName").GetString() == "Document 1")) &&
				items.Zip(items.Skip(1)).All(pair => pair.First.GetProperty("versionNumber").GetInt32() > pair.Second.GetProperty("versionNumber").GetInt32()) &&
				items.Count(item => item.GetProperty("changedFields").EnumerateArray().Any(field => field.GetProperty("fieldName").GetString() == "IsActive")) >= 2;
		});
		// Verify paging does not renumber the history and legacy types retain synthetic creation.
		var page = (await GetAndReadAsync<JsonElement>($"{Concessions}/{ids[0]}/versions?skipCount=1&maxResultCount=1")).GetProperty("data");
		page.GetProperty("items").GetArrayLength().ShouldBe(1);
		page.GetProperty("items")[0].GetProperty("versionNumber").GetInt32().ShouldBe(page.GetProperty("totalCount").GetInt32() - 1);
		var legacy = (await GetAndReadAsync<JsonElement>($"{Concessions}/{seeded.Concessions[0].Id}/versions")).GetProperty("data");
		legacy.GetProperty("totalCount").GetInt32().ShouldBe(1);
		legacy.GetProperty("items")[0].GetProperty("changeAction").GetString().ShouldBe("created");
		await MeasurePrepared(HttpMethod.Put, detailRoute, async i =>
		{
			var id = ids[i];
			var current = (await GetAndReadAsync<JsonElement>($"{Concessions}/{id}")).GetProperty("data");
			var input = ConcessionInput(i);
			input.Description = "Edited synthetic benchmark";
			input.ConcurrencyStamp = current.GetProperty("concurrencyStamp").GetString();
			return Request(HttpMethod.Put, $"{Concessions}/{id}", input);
		}, expected: ConcessionSuccess, requireFirstUnderTarget: true);
		await ChangeStatus(false);
		await MeasurePrepared(HttpMethod.Delete, detailRoute, i => Task.FromResult(Request(HttpMethod.Delete, $"{Concessions}/{ids[i]}")),
			expected: ConcessionSuccess, requireFirstUnderTarget: true);

		var routes = Inventory().Where(route => route.Contains("concession-types", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
		routes.Except(covered).ShouldBeEmpty("missing concession-type routes");
		covered.Except(routes).ShouldBeEmpty("unexpected concession-type routes");
		failures.ShouldBeEmpty("concession-type performance or response failures: " + string.Join(Environment.NewLine, failures));
	}

	private static ConcessionTypeRequest ConcessionInput(int index) => new()
	{
		Name = $"New concession benchmark {index:D2}",
		Description = "Synthetic benchmark",
		Documents = Enumerable.Range(1, 2).Select(i => new ConcessionTypeDocumentDto
		{
			DocumentName = $"Document {i}",
			MaxFileSizeBytes = 1024 * 1024,
			IsRequired = i == 1,
			AcceptedFormats = [DocumentType.Jpg, DocumentType.Jpeg, DocumentType.Png, DocumentType.Pdf]
		}).ToList()
	};

	private static bool ConcessionSuccess(HttpStatusCode status, string body) => status == HttpStatusCode.OK &&
		JsonSerializer.Deserialize<JsonElement>(body).GetProperty("success").GetBoolean();

	private static JsonElement? ConcessionData(HttpStatusCode status, string body)
	{
		if (!ConcessionSuccess(status, body)) return null;
		return JsonSerializer.Deserialize<JsonElement>(body).GetProperty("data");
	}
}
