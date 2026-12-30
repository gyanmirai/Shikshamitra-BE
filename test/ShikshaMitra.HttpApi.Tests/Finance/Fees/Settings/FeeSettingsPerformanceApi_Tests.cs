using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using ShikshaMitra.Finance.Fees.Settings.Dtos;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms.Dtos;
using ShikshaMitra.HttpApi.Controllers.Finance.Fees.Settings;
using Shouldly;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Finance.Fees.Settings;

[Collection(FeeSettingsPerformanceCollection.Name)]
public sealed partial class FeeSettingsPerformanceApi_Tests(
	FeeSettingsPerformanceApiTestFactory factory, ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory), IClassFixture<FeeSettingsPerformanceApiTestFactory>
{
	private const int Samples = 20;
	private const int ReadConcurrency = 4;
	private const int TargetMilliseconds = 1000;
	private const string Terms = "/api/finance/payment-terms";
	private const string Structures = "/api/fee-structures";
	private const string Categories = "/api/fee-categories";
	private const string Heads = "/api/fee-heads";
	private const string Charges = "/api/charge-categories";
	private const string Books = "/api/receipt-books";
	private const string Concessions = "/api/concession-types";
	private const string Metadata = "/api/fee-structures-metadata";
	private readonly HashSet<string> covered = new(StringComparer.Ordinal);
	private readonly List<string> failures = [];
	private sealed record Sample(double Elapsed, double App, double Db, double DbOpen, long QueryCount, bool Success);

	[FeeSettingsPerformanceFact]
	public async Task Every_settings_route_meets_the_local_PostgreSQL_p95_target()
	{
		var data = await SeedAsync();
		output.WriteLine($"PostgreSQL TestServer, synthetic authentication, host initialization and academic seed={factory.ColdHostMilliseconds:F1}ms");
		output.WriteLine("64 categories, 320 fee heads, 500 students with up to 12 due rows each, 32 terms and 53 draft/published structures.");
		output.WriteLine("First per-route sample, 20 warm samples; reads run four at a time and state-changing commands run sequentially.");

		await ReadScenariosAsync(data);
		await WriteScenariosAsync(data);

		// Enumerate controller metadata so newly added methods or aliases cannot silently
		// escape the benchmark. The complete set is checked after every scenario executes.
		var missing = Inventory().Except(covered).Order().ToArray();
		var unexpected = covered.Except(Inventory()).Order().ToArray();
		missing.ShouldBeEmpty("missing performance scenarios: " + string.Join(", ", missing));
		unexpected.ShouldBeEmpty("unknown routes: " + string.Join(", ", unexpected));
		failures.ShouldBeEmpty("performance or response failures: " + string.Join(Environment.NewLine, failures));
	}

	[FeeSettingsCategoryPerformanceFact]
	public async Task Fee_category_first_page_meets_the_local_PostgreSQL_target()
	{
		await SeedAsync();
		var year = Factory.SeededAcademicYearId;
		// Reproduce navigation in an already authenticated app without opening the fee-category page first.
		using var control = await Client.GetAsync($"{Charges}?academicYearId={year}&pageSize=1");
		control.IsSuccessStatusCode.ShouldBeTrue();
		await MeasurePrepared(HttpMethod.Get, Categories, _ => Task.FromResult(Request(HttpMethod.Get,
			$"{Categories}?academicYearId={year}&page=1&pageSize=10")), ReadConcurrency,
			scenario: "initial ten-item page", expected: (status, content) =>
				status == HttpStatusCode.OK && JsonSerializer.Deserialize<FeeCategoryListResponse>(content, JsonOptions) is { TotalCount: 64 } page &&
				page.Items.Count == 10 && page.Items.All(category => category.FeeHeads.Count == 5),
			requireFirstUnderTarget: true);
		failures.ShouldBeEmpty("first request or warm performance failed: " + string.Join(Environment.NewLine, failures));
	}

	[FeeSettingsInitialPagesPerformanceFact]
	public async Task Other_four_settings_initial_pages_meet_the_local_PostgreSQL_target()
	{
		await SeedAsync();
		var year = Factory.SeededAcademicYearId;
		var board = Factory.SeededBoardId;
		// Enter the settings area through an ordinary authenticated read, then open each
		// of the four screens once before measuring its concurrent warm requests.
		using var control = await Client.GetAsync($"{Categories}?academicYearId={year}&pageSize=1");
		control.IsSuccessStatusCode.ShouldBeTrue();
		var initialPages = new (string Route, string Url)[]
		{
			(Terms, $"{Terms}?academicYearId={year}&boardId={board}&includeArchived=true&maxResultCount=10"),
			(Metadata, $"{Metadata}?academicYearId={year}&page=1&pageSize=10"),
			("/api/{academicYearId}/concession-types", $"/api/{year}/concession-types?includeInactive=true&maxResultCount=10"),
			(Charges, $"{Charges}?academicYearId={year}&page=1&pageSize=10")
		};
		foreach (var (route, url) in initialPages)
			await MeasurePrepared(HttpMethod.Get, route, _ => Task.FromResult(Request(HttpMethod.Get, url)), ReadConcurrency,
				scenario: "initial ten-item settings page", requireFirstUnderTarget: true);
		failures.ShouldBeEmpty("first request or warm performance failed: " + string.Join(Environment.NewLine, failures));
	}

	private async Task ReadScenariosAsync(Dataset d)
	{
		var year = Factory.SeededAcademicYearId;
		var standard = Factory.SeededStandardId;
		var board = Factory.SeededBoardId;
		var workspace = $"feeStructureMetadataId={d.MetadataId}&standardId={standard}";
		var structure = d.Structures[0].Id;
		var term = d.Terms[0].Id;
		await Read(Charges, _ => $"{Charges}?academicYearId={year}&pageSize=20");
		await Read(Charges + "/{chargeCategoryId}", i => $"{Charges}/{d.Charges[i].Id}");
		await Read(Charges + "/{chargeCategoryId:guid}/usage", i => $"{Charges}/{d.Charges[i].Id}/usage");
		await Read(Charges + "/{chargeCategoryId:guid}/version-impact", i => $"{Charges}/{d.Charges[i].Id}/version-impact");
		await Read("/api/{academicYearId}/concession-types", _ => $"/api/{year}/concession-types?maxResultCount=20");
		await Read(Concessions + "/document-defaults", _ => Concessions + "/document-defaults");
		await Read(Concessions + "/{concessionTypeId:guid}", i => $"{Concessions}/{d.Concessions[i].Id}");
		await Read(Concessions + "/{concessionTypeId:guid}/versions", i => $"{Concessions}/{d.Concessions[i].Id}/versions?maxResultCount=20");
		await Read(Categories + "/options", _ => $"{Categories}/options?academicYearId={year}");
		await Read(Categories, _ => $"{Categories}?academicYearId={year}&pageSize=20");
		await Read(Categories + "/{id}", i => $"{Categories}/{d.Categories[i].Id}");
		await Read(Heads, _ => $"{Heads}?academicYearId={year}&pageSize=20");
		await Read(Heads + "/active", _ => $"{Heads}/active?academicYearId={year}");
		await Read(Heads + "/{id}", i => $"{Heads}/{d.Heads[i][0].Id}");
		await Read("/api/fee-head-modules", _ => "/api/fee-head-modules");
		await Read(Structures + "/summaries", _ => $"{Structures}/summaries?standardId={standard}");
		await Read(Structures + "/{id:guid}", i => $"{Structures}/{d.Structures[i].Id}");
		await Read(Structures + "/catalogue", _ => $"{Structures}/catalogue?{workspace}");
		await Read(Structures + "/term-schedule", _ => $"{Structures}/term-schedule?{workspace}&paymentTermId={term}&versionId={d.TermVersionId}");
		await Read(Structures, _ => $"{Structures}?standardId={standard}");
		await Read(Structures + "/academic-year-months", _ => $"{Structures}/academic-year-months?academicYearId={year}");
		await Read(Structures + "/context", _ => $"{Structures}/context?{workspace}");
		await Read(Structures + "/{id}/copy-policies", _ => $"{Structures}/{structure}/copy-policies?{workspace}");
		await Read(Structures + "/settings", _ => $"{Structures}/settings?{workspace}");
		await Read(Metadata, _ => $"{Metadata}?academicYearId={year}&pageSize=20");
		await Read(Terms, _ => $"{Terms}?academicYearId={year}&boardId={board}&maxResultCount=20");
		await Read(Terms + "/{paymentTermId}/usage", _ => $"{Terms}/{term}/usage");
		await Read(Terms + "/default-impact", _ => $"{Terms}/default-impact?academicYearId={year}&boardId={board}");
		await Read(Terms + "/{paymentTermId}", i => $"{Terms}/{d.Terms[i].Id}");
		await Read(Terms + "/{paymentTermId}/versions", i => $"{Terms}/{d.Terms[i].Id}/versions?maxResultCount=20");
		await Read(Terms + "/{paymentTermId}/impact-preview", _ => $"{Terms}/{term}/impact-preview");
		await Read(Terms + "/fee-structure-schedule-preview/{feeStructureId}", i => $"{Terms}/fee-structure-schedule-preview/{d.Structures[i].Id}");
		await Read(Books, _ => $"{Books}?academicYearId={year}&pageSize=20");
		await Read(Books + "/{receiptBookId}", i => $"{Books}/{d.Books[i].Id}");

		// Additional expensive search and reference-count cases use the actual populated references.
		await Measure(HttpMethod.Get, Categories, _ => Request(HttpMethod.Get,
			$"{Categories}?academicYearId={year}&pageSize=20&sortBy=totalFeeHeads&sortDirection=desc"),
			ReadConcurrency, scenario: "head-count sort");
		await Measure(HttpMethod.Get, Charges, _ => Request(HttpMethod.Get,
			$"{Charges}?academicYearId={year}&pageSize=20&search=Benchmark%20income"),
			ReadConcurrency, scenario: "income-category search");
		await Measure(HttpMethod.Get, Heads + "/{id}", _ => Request(HttpMethod.Get, $"{Heads}/{d.Heads[0][0].Id}"),
			ReadConcurrency, scenario: "500 assigned students");
		await Measure(HttpMethod.Get, Categories + "/{id}", _ => Request(HttpMethod.Get, $"{Categories}/{d.Categories[0].Id}"),
			ReadConcurrency, scenario: "500 assigned students");
		await Measure(HttpMethod.Get, Categories, _ => Request(HttpMethod.Get,
			$"{Categories}?academicYearId={year}&pageSize=20&sortBy=name&sortDirection=asc"),
			ReadConcurrency, scenario: "first page with referenced category");
		await Measure(HttpMethod.Get, Terms, _ => Request(HttpMethod.Get,
			$"{Terms}?academicYearId={year}&boardId={board}&search=Benchmark%20term%2000&maxResultCount=20"),
			ReadConcurrency, scenario: "referenced term");
	}

	private Task Read(string route, Func<int, string> actual) =>
		Measure(HttpMethod.Get, route, i => Request(HttpMethod.Get, actual(i)), ReadConcurrency);

	private static HttpRequestMessage Request(HttpMethod method, string url, object? body = null) =>
		new(method, url) { Content = body == null ? null : JsonContent.Create(body, options: JsonOptions) };

	private Task Measure(HttpMethod method, string route, Func<int, HttpRequestMessage> build,
		int concurrency = 1, string? scenario = null, Func<HttpStatusCode, string, bool>? expected = null) =>
		MeasurePrepared(method, route, i => Task.FromResult(build(i)), concurrency, scenario, expected);

	private async Task MeasurePrepared(HttpMethod method, string route, Func<int, Task<HttpRequestMessage>> build,
		int concurrency = 1, string? scenario = null, Func<HttpStatusCode, string, bool>? expected = null,
		bool requireFirstUnderTarget = false)
	{
		var key = $"{method.Method} {route}";
		covered.Add(key);
		var label = scenario == null ? key : $"{key} ({scenario})";
		expected ??= (status, _) => (int)status is >= 200 and < 300;

		async Task<Sample> Send(int index)
		{
			// Prepare concurrency stamps and other preconditions outside the measurement.
			using var request = await build(index);
			var started = Stopwatch.GetTimestamp();
			using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseContentRead);
			var content = await response.Content.ReadAsStringAsync();
			var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
			var timings = new Dictionary<string, double>(StringComparer.Ordinal);
			if (response.Headers.TryGetValues("Server-Timing", out var headers))
				foreach (var header in headers.SelectMany(value => value.Split(',')))
				{
					var parts = header.Trim().Split(";dur=", 2, StringSplitOptions.None);
					if (parts.Length == 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
						timings[parts[0]] = ms;
				}

			var count = response.Headers.TryGetValues("X-Test-Db-Command-Count", out var counts) &&
				long.TryParse(counts.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var commands)
					? commands : -1;
			var valid = expected(response.StatusCode, content) && timings.ContainsKey("app") &&
				timings.ContainsKey("db") && timings.ContainsKey("db-open") && count >= 0;
			if (!valid)
				output.WriteLine($"{label}: sample {index}, HTTP {(int)response.StatusCode}, metrics available={count >= 0}");
			return new(elapsed, timings.GetValueOrDefault("app"), timings.GetValueOrDefault("db"),
				timings.GetValueOrDefault("db-open"), count, valid);
		}

		try
		{
			var first = await Send(0);
			var samples = new Sample[Samples];
			for (var offset = 0; offset < Samples; offset += concurrency)
			{
				var batch = await Task.WhenAll(Enumerable.Range(offset + 1, Math.Min(concurrency, Samples - offset)).Select(Send));
				batch.CopyTo(samples, offset);
			}
			var errors = samples.Count(sample => !sample.Success) + (first.Success ? 0 : 1);
			double P(Func<Sample, double> getter, double percentile)
			{
				var sorted = samples.Select(getter).Order().ToArray();
				return sorted[(int)Math.Ceiling(sorted.Length * percentile) - 1];
			}
			var p95 = P(s => s.Elapsed, .95);
			output.WriteLine($"{label}: first={first.Elapsed:F1}ms first-db={first.Db:F1}ms first-queries={first.QueryCount}; n={Samples} concurrency={concurrency} errors={errors}; " +
				$"p50={P(s => s.Elapsed, .50):F1}ms p95={p95:F1}ms p99={P(s => s.Elapsed, .99):F1}ms app-p95={P(s => s.App, .95):F1}ms " +
				$"db-p95={P(s => s.Db, .95):F1}ms db-open-p95={P(s => s.DbOpen, .95):F1}ms queries-p95={P(s => s.QueryCount, .95):F0}");
			if (errors != 0 || p95 >= TargetMilliseconds || (requireFirstUnderTarget && first.Elapsed >= TargetMilliseconds))
				failures.Add($"{label}: errors={errors}, first={first.Elapsed:F1}ms, p95={p95:F1}ms");
		}
		catch (Exception error)
		{
			// Retain later independent routes, and fail the final test. Avoid logging response
			// content, authentication information or connection strings.
			failures.Add($"{label}: {error.GetType().Name}");
			output.WriteLine($"{label}: scenario failed ({error.GetType().Name})");
		}
	}

	private static HashSet<string> Inventory()
	{
		var controllers = new[]
		{
			typeof(ChargeCategoryController), typeof(ConcessionTypeController), typeof(FeeCategoryController),
			typeof(FeeHeadController), typeof(FeeHeadModuleController), typeof(FeeStructureController),
			typeof(FeeStructureMetadataController), typeof(PaymentTermController), typeof(ReceiptBookController)
		};
		return controllers.SelectMany(controller =>
		{
			var prefix = "/" + controller.GetCustomAttribute<RouteAttribute>()!.Template;
			return controller.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public)
				.SelectMany(action => action.GetCustomAttributes<HttpMethodAttribute>())
				.SelectMany(attribute => attribute.HttpMethods.Select(method =>
					method + " " + prefix + (string.IsNullOrEmpty(attribute.Template) ? "" : "/" + attribute.Template)));
		}).ToHashSet(StringComparer.Ordinal);
	}
}
