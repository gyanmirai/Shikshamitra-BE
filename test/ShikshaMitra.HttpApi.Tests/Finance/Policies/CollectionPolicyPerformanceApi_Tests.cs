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
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Application.Dtos;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Finance.Policies;

[Collection(CollectionPolicyPerformanceCollection.Name)]
public sealed class CollectionPolicyPerformanceApi_Tests(
	CollectionPolicyPerformanceApiTestFactory factory, ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory), IClassFixture<CollectionPolicyPerformanceApiTestFactory>
{
	private const int Samples = 20;
	private const int ReadConcurrency = 4;
	private const int TargetMilliseconds = 1000;
	private const string Policies = "/api/finance/collection-policies";
	private const string Item = Policies + "/{id:guid}";
	private const string Windows = Policies + "/exception-windows";
	private Guid categoryId;
	private readonly HashSet<string> covered = new(StringComparer.Ordinal);
	private readonly List<string> failures = [];
	private sealed record Sample(double Elapsed, double App, double Db, double DbOpen, long QueryCount, bool Success);
	private sealed record Dataset(CollectionPolicy[] Active, CollectionPolicy[] Draft, CollectionPolicy[] Archived, CollectionPolicyExceptionWindow[] Windows);

	[CollectionPolicyPerformanceFact]
	public async Task Every_collection_policy_route_meets_the_local_PostgreSQL_p95_target()
	{
		var data = await SeedAsync();
		var year = Factory.SeededAcademicYearId;
		output.WriteLine($"PostgreSQL TestServer, synthetic authentication, host initialization and academic seed={factory.ColdHostMilliseconds:F1}ms");
		output.WriteLine("60 active, 42 draft, 21 archived policies, five versions each, 120 fee structures and 63 exception windows.");
		output.WriteLine("First per-route request plus 20 measured requests, reads concurrent at four, writes sequential and use separate records.");

		await Read(Policies, _ => $"{Policies}?academicYearId={year}&maxResultCount=50");
		await Measure(HttpMethod.Get, Policies, _ => Request(HttpMethod.Get,
			$"{Policies}?academicYearId={year}&status=Active&search=Benchmark&sorting=policyName%20desc&maxResultCount=50"),
			ReadConcurrency, "filtered active page");
		await Read(Item, i => $"{Policies}/{data.Active[i].Id}");
		await Read(Item + "/version-impact", i => $"{Policies}/{data.Active[i].Id}/version-impact");
		await Read(Item + "/versions", i => $"{Policies}/{data.Active[i].Id}/versions?maxResultCount=20");
		await Measure(HttpMethod.Post, Item + "/simulate", i => Request(HttpMethod.Post,
			$"{Policies}/{data.Active[i].Id}/simulate", new CollectionPolicySimulateRequestDto { DaysLate = 14, OutstandingAmount = 12000m }), ReadConcurrency);
		await Measure(HttpMethod.Post, Policies, i => Request(HttpMethod.Post, Policies, Input($"Created {i}", "Active")));
		await Measure(HttpMethod.Put, Item, i =>
		{
			var entity = data.Draft[i];
			var input = Input(entity.PolicyName, "Draft");
			input.PolicyCode = entity.PolicyCode;
			return Request(HttpMethod.Put, $"{Policies}/{entity.Id}", input);
		});
		await Measure(HttpMethod.Post, Item + "/clone", i => Request(HttpMethod.Post,
			$"{Policies}/{data.Active[i].Id}/clone", new CollectionPolicyCloneRequestDto()));
		await Measure(HttpMethod.Delete, Item, i => Request(HttpMethod.Delete, $"{Policies}/{data.Draft[i + Samples + 1].Id}"));
		await Measure(HttpMethod.Post, Item + "/unarchive", i => Request(HttpMethod.Post, $"{Policies}/{data.Archived[i].Id}/unarchive"));

		await Read(Windows, _ => Windows);
		await Measure(HttpMethod.Get, Windows, _ => Request(HttpMethod.Get,
			$"{Windows}?scope=AcademicYear&activeOn=2025-11-15"), ReadConcurrency, "active academic-year window");
		await Measure(HttpMethod.Post, Windows, i => Request(HttpMethod.Post, Windows,
			new CreateCollectionPolicyExceptionWindowDto
			{
				Scope = "AcademicYear", ScopeId = year,
				StartDate = new DateTime(2027, 1, 1).AddDays(i * 2),
				EndDate = new DateTime(2027, 1, 2).AddDays(i * 2),
				Effect = "SuspendLateFeeAccrual", Reason = "Synthetic closure"
			}));
		await Measure(HttpMethod.Delete, Windows + "/{id:guid}", i =>
			Request(HttpMethod.Delete, $"{Windows}/{data.Windows[i].Id}"));
		Inventory().Except(covered).ShouldBeEmpty();
		covered.Except(Inventory()).ShouldBeEmpty();
		await VerifyContractsAsync(data);
		failures.ShouldBeEmpty(string.Join(Environment.NewLine, failures));
	}

	private async Task VerifyContractsAsync(Dataset data)
	{
		var policyId = data.Active[1].Id;
		var detail = await Client.GetFromJsonAsync<CollectionPolicyDto>($"{Policies}/{policyId}", JsonOptions);
		detail.ShouldNotBeNull();
		detail.IsUsedInDownstream.ShouldBeTrue();
		detail.CurrentVersionId.ShouldNotBeNull();
		var history = await Client.GetFromJsonAsync<PagedResultDto<FinancePolicyVersionDto>>(
			$"{Policies}/{policyId}/versions?versionId={detail.CurrentVersionId}", JsonOptions);
		history.ShouldNotBeNull();
		history.TotalCount.ShouldBe(1);
		history.Items.Single().Id.ShouldBe(detail.CurrentVersionId.Value);
		var impact = await Client.GetFromJsonAsync<FinancePolicyVersionImpactDto>($"{Policies}/{policyId}/version-impact", JsonOptions);
		impact.ShouldNotBeNull();
		impact.DraftFeeStructureCount.ShouldBe(1);
		impact.PublishedFeeStructureCount.ShouldBe(1);
		impact.EligiblePublishedFeeStructureCount.ShouldBe(1);
		var windows = await Client.GetFromJsonAsync<List<CollectionPolicyExceptionWindowDto>>(Windows, JsonOptions);
		windows.ShouldNotBeNull();
		windows.ShouldNotContain(row => row.Id == data.Windows[0].Id);

		const string view = "Finance.Policies.CollectionPolicy.View";
		using var deniedClone = Request(HttpMethod.Post, $"{Policies}/{policyId}/clone", new CollectionPolicyCloneRequestDto());
		deniedClone.Headers.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, view);
		using var cloneResponse = await Client.SendAsync(deniedClone);
		cloneResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var deniedDelete = Request(HttpMethod.Delete, $"{Windows}/{data.Windows[0].Id}");
		deniedDelete.Headers.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, view);
		using var deleteResponse = await Client.SendAsync(deniedDelete);
		deleteResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var deniedRead = Request(HttpMethod.Get, $"{Policies}/{policyId}");
		deniedRead.Headers.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "Finance.Policies.CollectionPolicy.Add");
		using var readResponse = await Client.SendAsync(deniedRead);
		readResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		// Seed a separate tenant's policy within the disposable database and verify that
		// the current tenant's read boundary cannot expose the policy or its history.
		var foreignId = Guid.NewGuid();
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			var foreignTenant = Guid.NewGuid();
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(foreignTenant);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
			var policy = new CollectionPolicy(foreignId, foreignTenant, Factory.SeededAcademicYearId,
				new CollectionPolicyUpdateModel("Foreign tenant fixture", "FOREIGN-PERF", null,
					CollectionPolicyStatus.Draft, false, null, null, false, 0, [], LateFeeCalculationType.Flat,
					null, null, PercentageBaseType.OutstandingAmount, null, null, null, CompoundFrequencyType.Daily,
					[], [], RoundingMethodType.RoundUp, false, null, null, null, false, false, false, [], true));
			await services.GetRequiredService<IRepository<CollectionPolicy, Guid>>().InsertAsync(policy);
			await unit.CompleteAsync();
		}
		using var foreignDetail = await Client.GetAsync($"{Policies}/{foreignId}");
		foreignDetail.IsSuccessStatusCode.ShouldBeFalse();
		using var foreignHistory = await Client.GetAsync($"{Policies}/{foreignId}/versions");
		foreignHistory.IsSuccessStatusCode.ShouldBeFalse();
		var foreignSearch = await Client.GetFromJsonAsync<PagedResultDto<CollectionPolicyDto>>(
			$"{Policies}?academicYearId={Factory.SeededAcademicYearId}&search=Foreign%20tenant%20fixture", JsonOptions);
		foreignSearch.ShouldNotBeNull();
		foreignSearch.TotalCount.ShouldBe(0);
		output.WriteLine("Contract, action-permission and tenant-isolation assertions passed.");
	}

	private CreateUpdateCollectionPolicyDto Input(string name, string status) => new()
	{
		AcademicYearId = Factory.SeededAcademicYearId,
		PolicyName = name,
		PolicyCode = $"CP-{Guid.NewGuid():N}"[..27],
		Status = status,
		EnableLateFee = true,
		GracePeriodDays = 7,
		LateFeeType = "PerDay",
		AmountPerDay = 20,
		LateFeeIncomeCategoryId = categoryId,
		MaximumLateFeeAmount = 2000
	};

	private async Task<Dataset> SeedAsync()
	{
		var year = Factory.SeededAcademicYearId;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.Parse(TestAuthHandler.TestUserId);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var category = new TransactionCategory(Guid.NewGuid(), tenantId, year, TransactionType.Income,
			"Synthetic late fee income", null, code: "PERF-LATE");
		categoryId = category.Id;
		await services.GetRequiredService<IRepository<TransactionCategory, Guid>>().InsertAsync(category);
		var metadata = new FeeStructureMetadata(Guid.NewGuid(), tenantId, year, Factory.SeededBoardId,
			Factory.SeededMediumId, null, "Synthetic fee structure metadata");
		await services.GetRequiredService<IRepository<FeeStructureMetadata, Guid>>().InsertAsync(metadata);
		var policies = new List<CollectionPolicy>();
		var versions = new List<FinancePolicyVersion>();
		var structures = new List<FeeStructure>();
		var windows = new List<CollectionPolicyExceptionWindow>();
		for (var i = 0; i < 123; i++)
		{
			var input = Input($"Benchmark policy {i:D3}", i < 60 ? "Active" : "Draft");
			input.PolicyCode = $"CP-PERF-{i:D3}";
			input.IsDefault = i == 0;
			var model = new CollectionPolicyUpdateModel(input.PolicyName, input.PolicyCode, null,
				Enum.Parse<CollectionPolicyStatus>(input.Status), input.IsDefault,
				new DateTime(2025, 6, 1), new DateTime(2026, 5, 31), true, 7, [],
				LateFeeCalculationType.PerDay, null, null, PercentageBaseType.OutstandingAmount,
				20, null, null, CompoundFrequencyType.Daily, [], [], RoundingMethodType.RoundUp,
				false, null, 2000, null, false, false, false, [], true, categoryId);
			var policy = new CollectionPolicy(Guid.NewGuid(), tenantId, year, model);
			policies.Add(policy);
			for (var version = 1; version <= 5; version++)
			{
				if (version > 1)
				{
					if (i >= 102 && version == 5) policy.Archive();
					else policy.Update(model);
				}
				var snapshot = new FinancePolicyVersion(Guid.NewGuid(), tenantId, "collection", policy.Id, year,
					policy.Version, policy.PolicyName, policy.Status.ToString(), policy.ToSnapshot().Serialize(),
					version == 1 ? "created" : "edited") { CreatorId = userId };
				versions.Add(snapshot);
				if (i < 60 && version == 5)
					for (var j = 0; j < 2; j++)
					{
						var structure = new FeeStructure(Guid.NewGuid(), tenantId, metadata.Id,
							Factory.SeededStandardId, $"Synthetic structure {i}-{j}");
						structure.AttachCollectionPolicy(policy.Id, snapshot.Id);
						if (j == 1) structure.Lock();
						structures.Add(structure);
					}
			}
		}
		for (var i = 0; i < 63; i++)
		{
			var start = new DateTime(2025, 11, 15).AddDays(i * 2);
			windows.Add(new CollectionPolicyExceptionWindow(Guid.NewGuid(), tenantId, ExceptionWindowScope.AcademicYear,
				year, start, start.AddDays(1), ExceptionWindowEffect.ExtendGracePeriod, 3, "BENCH", "Synthetic closure", userId));
		}
		await services.GetRequiredService<IRepository<CollectionPolicy, Guid>>().InsertManyAsync(policies);
		await services.GetRequiredService<IRepository<FinancePolicyVersion, Guid>>().InsertManyAsync(versions);
		await services.GetRequiredService<IRepository<FeeStructure, Guid>>().InsertManyAsync(structures);
		await services.GetRequiredService<IRepository<CollectionPolicyExceptionWindow, Guid>>().InsertManyAsync(windows);
		await unit.CompleteAsync();
		return new(policies.Take(60).ToArray(), policies.Skip(60).Take(42).ToArray(),
			policies.Skip(102).ToArray(), windows.Skip(1).Take(21).ToArray());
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
		var controllers = new[] { typeof(CollectionPoliciesController), typeof(CollectionPolicyExceptionWindowsController) };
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
