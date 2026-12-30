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
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Controllers.Finance.Policies;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Finance.Policies;

[Collection(ConcessionPolicyPerformanceCollection.Name)]
public sealed class ConcessionPolicyPerformanceApi_Tests(
	ConcessionPolicyPerformanceApiTestFactory factory, ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory), IClassFixture<ConcessionPolicyPerformanceApiTestFactory>
{
	private const int Samples = 20;
	private const int ReadConcurrency = 4;
	private const int TargetMilliseconds = 1000;
	private const string Policies = "/api/finance/concession-policies";
	private const string Item = Policies + "/{id:guid}";
	private readonly HashSet<string> covered = new(StringComparer.Ordinal);
	private readonly List<string> failures = [];
	private sealed record Sample(double Elapsed, double App, double Db, double DbOpen, long QueryCount, bool Success);
	private sealed record Dataset(ConcessionPolicy[] Active, ConcessionPolicy[] Draft, ConcessionPolicy[] Archived);

	[ConcessionPolicyPerformanceFact]
	public async Task Every_concession_policy_route_meets_the_local_PostgreSQL_p95_target()
	{
		var data = await SeedAsync();
		var year = Factory.SeededAcademicYearId;
		output.WriteLine($"PostgreSQL TestServer, synthetic authentication, host initialization and academic seed={factory.ColdHostMilliseconds:F1}ms");
		output.WriteLine("60 active, 42 draft, 21 archived policies, five versions each and 600 historical requests.");
		output.WriteLine("First per-route request plus 20 measured requests, reads concurrent at four, writes sequential and use separate records.");

		// Match the initial screen for an academic year with no concession policies.
		var emptyYear = Guid.NewGuid();
		await Measure(HttpMethod.Get, Policies, _ => Request(HttpMethod.Get,
			$"{Policies}?academicYearId={emptyYear}&includeArchived=true&skipCount=0&maxResultCount=10"),
			ReadConcurrency, "empty academic year", (status, content) =>
				status == HttpStatusCode.OK && IsEmptyPage(content));
		await Read(Policies, _ => $"{Policies}?academicYearId={year}&maxResultCount=50");
		await Measure(HttpMethod.Get, Policies, _ => Request(HttpMethod.Get,
			$"{Policies}?academicYearId={year}&status=Active&search=Benchmark&sorting=policyName%20desc&maxResultCount=50"),
			ReadConcurrency, "filtered active page");
		await Read(Item, i => $"{Policies}/{data.Active[i].Id}");
		await Read(Item + "/impact", i => $"{Policies}/{data.Active[i].Id}/impact");
		await Read(Item + "/version-impact", i => $"{Policies}/{data.Active[i].Id}/version-impact");
		await Read(Item + "/versions", i => $"{Policies}/{data.Active[i].Id}/versions?maxResultCount=20");
		await Measure(HttpMethod.Post, Item + "/simulate", i => Request(HttpMethod.Post,
			$"{Policies}/{data.Active[i].Id}/simulate", new ConcessionPolicySimulateRequestDto { EligibleBase = 12000m }), ReadConcurrency);
		await Measure(HttpMethod.Post, Policies, i => Request(HttpMethod.Post, Policies, Input($"Created {i}", "Active")));
		await Measure(HttpMethod.Put, Item, i =>
		{
			var entity = data.Draft[i];
			var input = Input(entity.PolicyName, "Draft");
			input.ConcurrencyStamp = entity.ConcurrencyStamp;
			input.PolicyCode = entity.PolicyCode;
			return Request(HttpMethod.Put, $"{Policies}/{entity.Id}", input);
		});
		await Measure(HttpMethod.Post, Item + "/clone", i => Request(HttpMethod.Post,
			$"{Policies}/{data.Active[i].Id}/clone", new ConcessionPolicyCloneRequestDto()));
		await Measure(HttpMethod.Delete, Item, i => Request(HttpMethod.Delete, $"{Policies}/{data.Draft[i + Samples + 1].Id}"));
		await Measure(HttpMethod.Post, Item + "/unarchive", i => Request(HttpMethod.Post, $"{Policies}/{data.Archived[i].Id}/unarchive"));

		Inventory().Except(covered).ShouldBeEmpty();
		covered.Except(Inventory()).ShouldBeEmpty();
		failures.ShouldBeEmpty(string.Join(Environment.NewLine, failures));
	}

	private static bool IsEmptyPage(string content)
	{
		using var document = JsonDocument.Parse(content);
		return document.RootElement.GetProperty("totalCount").GetInt64() == 0 &&
			document.RootElement.GetProperty("items").GetArrayLength() == 0;
	}

	private CreateUpdateConcessionPolicyDto Input(string name, string status) => new()
	{
		AcademicYearId = Factory.SeededAcademicYearId,
		PolicyName = name,
		Status = status,
		ValueSource = "PolicyFixed",
		CalculationMethod = "FixedAmount",
		FixedAmount = 150m,
		ApplyOn = "AllOutstanding"
	};

	private async Task<Dataset> SeedAsync()
	{
		var year = Factory.SeededAcademicYearId;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var policies = new List<ConcessionPolicy>();
		var versions = new List<FinancePolicyVersion>();
		var requests = new List<ConcessionRequest>();
		var type = new ConcessionType(Guid.NewGuid(), tenantId, year, "Synthetic policy benchmark type");
		await services.GetRequiredService<IRepository<ConcessionType, Guid>>().InsertAsync(type);
		for (var i = 0; i < 123; i++)
		{
			var status = i < 60 ? ConcessionPolicyStatus.Active : ConcessionPolicyStatus.Draft;
			var model = new ConcessionPolicyUpdateModel($"Benchmark policy {i:D3}", $"POL-PERF-{i:D3}",
				"Synthetic concession rules", status, i == 0, ConcessionValueSource.PolicyFixed,
				ConcessionCalculationMethod.FixedAmount, null, 100m, null, null, ConcessionApplyOn.AllOutstanding,
				RoundingMethodType.RoundUp);
			var policy = new ConcessionPolicy(Guid.NewGuid(), tenantId, year, model);
			policies.Add(policy);
			for (var version = 1; version <= 5; version++)
			{
				if (version > 1)
				{
					if (i >= 102 && version == 5) policy.Archive();
					else policy.Update(model);
				}
				var snapshot = new FinancePolicyVersion(Guid.NewGuid(), tenantId, "concession", policy.Id, year,
					policy.Version, policy.PolicyName, policy.Status.ToString(), JsonSerializer.Serialize(policy.ToSnapshot()),
					version == 1 ? "created" : "edited") { CreatorId = Guid.Parse(TestAuthHandler.TestUserId) };
				versions.Add(snapshot);
				if (i < 60 && version == 5)
					for (var j = 0; j < 10; j++)
						requests.Add(new ConcessionRequest(Guid.NewGuid(), tenantId, Guid.NewGuid(), Guid.NewGuid(),
							policy.Id, snapshot.Id, type.Id, year, Factory.SeededBoardId, Factory.SeededMediumId,
							Factory.SeededStandardId, Factory.SeededDivisionId, "Synthetic reference", ConcessionRequestStatus.Draft));
			}
		}
		await services.GetRequiredService<IRepository<ConcessionPolicy, Guid>>().InsertManyAsync(policies);
		await services.GetRequiredService<IRepository<FinancePolicyVersion, Guid>>().InsertManyAsync(versions);
		await services.GetRequiredService<IRepository<ConcessionRequest, Guid>>().InsertManyAsync(requests);
		await unit.CompleteAsync();
		return new(policies.Take(60).ToArray(), policies.Skip(60).Take(42).ToArray(), policies.Skip(102).ToArray());
	}

	private Task Read(string route, Func<int, string> actual) =>
		Measure(HttpMethod.Get, route, i => Request(HttpMethod.Get, actual(i)), ReadConcurrency);

	private static HttpRequestMessage Request(HttpMethod method, string url, object? body = null) =>
		new(method, url) { Content = body == null ? null : JsonContent.Create(body, options: JsonOptions) };

	private Task Measure(HttpMethod method, string route, Func<int, HttpRequestMessage> build,
		int concurrency = 1, string? scenario = null, Func<HttpStatusCode, string, bool>? expected = null) =>
		MeasurePrepared(method, route, i => Task.FromResult(build(i)), concurrency, scenario, expected);

	private async Task MeasurePrepared(HttpMethod method, string route, Func<int, Task<HttpRequestMessage>> build,
		int concurrency = 1, string? scenario = null, Func<HttpStatusCode, string, bool>? expected = null)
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
			if (errors != 0 || p95 >= TargetMilliseconds)
				failures.Add($"{label}: errors={errors}, p95={p95:F1}ms");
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
		var controllers = new[] { typeof(ConcessionPoliciesController) };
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
