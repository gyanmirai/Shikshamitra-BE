using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.Finance.Fees.Receipts;
using ShikshaMitra.Finance.ExternalReceivables;
using ShikshaMitra.Finance.FeeCollectionTests;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Finance.FeeCollections;

public sealed class FeeCollectionPerformanceFactAttribute : FactAttribute
{
	public FeeCollectionPerformanceFactAttribute()
	{
		if (Environment.GetEnvironmentVariable("FEE_COLLECTION_PERF") != "1")
			Skip = "Set FEE_COLLECTION_PERF=1 to run the local Fee Collection benchmark.";
	}
}

public sealed class FeeCollectionPerformanceApiTestFactory : FinanceReceiptApiTestFactory
{
	private readonly string? connectionString = ReadPostgresConnectionString();
	public bool IsPostgres => connectionString != null;
	protected override bool SeedTransactionally => IsPostgres;

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
			new Dictionary<string, string?> { ["PerformanceDiagnostics:IncludeRequestPhases"] = "true" }));
		if (IsPostgres)
		{
			builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
				new Dictionary<string, string?> { ["ConnectionStrings:Default"] = connectionString }));
			builder.ConfigureTestServices(services => services.AddTransient<IReceiptNumberSequenceRepository, EfCoreReceiptNumberSequenceRepository>());
		}
	}

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		if (!IsPostgres)
		{
			base.ConfigureTestDatabase(services);
			return;
		}
		services.Configure<AbpDbContextOptions>(options => options.Configure(context => UseTestPostgres(context, connectionString)));
		using var database = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(connectionString).Options);
		// CreateTables fails on an existing schema. Never reset a school database from this fixture.
		database.GetService<IRelationalDatabaseCreator>().CreateTables();
	}

	private static string? ReadPostgresConnectionString()
	{
		var value = Environment.GetEnvironmentVariable("FEE_COLLECTION_PERF_TEST_POSTGRES");
		if (string.IsNullOrWhiteSpace(value)) return null;
		var connection = new NpgsqlConnectionStringBuilder(value);
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			connection.Database?.StartsWith("fee_collection_perf_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Fee Collection benchmarks require a disposable loopback fee_collection_perf_* database.");
		return connection.ConnectionString;
	}
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class FeeCollectionPerformanceCollection
{
	public const string Name = "Fee Collection performance";
}

[Collection(FeeCollectionPerformanceCollection.Name)]
public sealed class FeeCollectionPerformanceApi_Tests(FeeCollectionPerformanceApiTestFactory factory, ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory), IClassFixture<FeeCollectionPerformanceApiTestFactory>
{
	private const string Root = "/api/fee-collections";
	private const int Samples = FeeCollectionRequestBenchmark.Samples;
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);
	private sealed record Payer(Guid StudentId, Guid DueFeeId, Guid ChargeId);

	[FeeCollectionPerformanceFact]
	public async Task Measures_all_primary_routes_with_scoped_roster_and_independent_writes()
	{
		var roster = factory.IsPostgres ? 500 : 100;
		var year = Factory.SeededAcademicYearId;
		ShikshaMitra.Finance.ConcessionRequests.ConcessionRequestTestHelper.DefaultAcademicYearId = year;
		var feeHeadId = await FeeCollectionTestHelper.CreateFeeHeadAsync(Client);
		var payers = await SeedRosterAsync(roster, feeHeadId);
		var criteria = $"academicYearId={year}&boardId={Factory.SeededBoardId}&educationMediumId={Factory.SeededMediumId}&studentRecordsOnly=true&search=FeePerfRoster";
		var results = new Dictionary<string, double>();
		output.WriteLine($"{(factory.IsPostgres ? "PostgreSQL" : "SQLite diagnostic")} TestServer, synthetic authentication, {roster} students, {Samples} measured requests per scenario.");

		await Measure("summary-page", i => Client.GetAsync($"{Root}?{criteria}&maxResultCount=25&skipCount={(i % 4) * 25}"), HttpStatusCode.OK, results);
		await Measure("summary-sorted", _ => Client.GetAsync($"{Root}?{criteria}&maxResultCount=25&sortBy=pendingFees&sortOrder=desc"), HttpStatusCode.OK, results);
		await Measure("export-csv", _ => Client.GetAsync($"{Root}/export?{criteria}&format=0"), HttpStatusCode.OK, results);
		await Measure("export-xlsx", _ => Client.GetAsync($"{Root}/export?{criteria}&format=1"), HttpStatusCode.OK, results);
		await Measure("collect-form", i => Client.GetAsync($"{Root}/{payers[i].StudentId}/collect-form?academicYearId={year}"), HttpStatusCode.OK, results);
		await Measure("fee-details", i => Client.GetAsync($"{Root}/{payers[i].StudentId}/fee-details?academicYearId={year}"), HttpStatusCode.OK, results);

		var commands = new List<CollectFeeInput>();
		foreach (var payer in payers.Take(Samples + 1))
		{
			var form = await GetAndReadAsync<FeeCollectFormDto>($"{Root}/{payer.StudentId}/collect-form?academicYearId={year}");
			var command = FeeCollectionTestHelper.BuildCollectFeeInput(payer.StudentId, year, feeHeadId, payer.DueFeeId, 1000);
			command.AutomaticAllocation = new() { Revision = form.AllocationRevision!, DueFeeIds = [payer.DueFeeId], ChargeIds = [] };
			commands.Add(command);
		}
		await Measure("receipt-preview", i => Client.PostAsJsonAsync($"{Root}/receipt-preview", commands[i], JsonOptions), HttpStatusCode.OK, results);
		await Measure("collect", i => Client.PostAsJsonAsync(Root, commands[i], JsonOptions), HttpStatusCode.Created, results);
		await Measure("partial-waiver", i => Client.PostAsJsonAsync($"{Root}/waivers/with-amount", Waiver(payers[i], 25m), JsonOptions), HttpStatusCode.Created, results);
		await Measure("full-waiver", i => Client.PostAsJsonAsync($"{Root}/waivers", Waiver(payers[i], null), JsonOptions), HttpStatusCode.Created, results);

		// SQLite's single in-memory connection and synthetic authentication are useful for diagnostics only.
		if (factory.IsPostgres)
		{
			// Add the overflow case only after the last measured request.
			await AssertOversizedPendingBalanceAsync(criteria, feeHeadId, roster);
			foreach (var (route, p95) in results) p95.ShouldBeLessThan(1000, route);
		}
	}

	private async Task AssertOversizedPendingBalanceAsync(string criteria, Guid feeHeadId, int roster)
	{
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var student = new Student(Guid.NewGuid(), TenantId, "FeePerfRosterOverflow", null, "Synthetic",
				Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId,
				Factory.SeededStandardId, Factory.SeededDivisionId, status: StudentLifeCycleStatusEnum.Enrolled);
			await services.GetRequiredService<IRepository<Student, Guid>>().InsertAsync(student);
			// Each installment fits numeric(18,2). The combined 9.6e18 paise exceed PostgreSQL bigint.
			var dues = Enumerable.Range(0, 12).Select(month => new DueFee(Guid.NewGuid(), TenantId, student.Id,
				feeHeadId, (MonthEnum)month, 2025, false, 8_000_000_000_000_000m, null)).ToList();
			await services.GetRequiredService<IDueFeeRepository>().InsertManyAsync(dues);
			await uow.CompleteAsync();
		}

		var sorted = $"{Root}?{criteria}&maxResultCount=1&sortBy=pendingFees&sortOrder=asc";
		var valid = await GetAndReadAsync<PagedResultDto<FeeCollectionSummaryItemDto>>($"{sorted}&skipCount={roster - 1}");
		valid.TotalCount.ShouldBe(roster + 1);
		valid.Items.Single().PendingFees.ShouldBe(12_000d);
		using var oversized = await Client.GetAsync($"{sorted}&skipCount={roster}");
		((int)oversized.StatusCode).ShouldBeInRange(400, 499);
		(await oversized.Content.ReadAsStringAsync()).ShouldContain(FinanceMoneyErrorCodes.ReviewRequired);
	}

	private async Task Measure(string route, Func<int, Task<HttpResponseMessage>> request, HttpStatusCode expected,
		Dictionary<string, double> results)
	{
		var concurrency = factory.IsPostgres && route is not ("collect" or "partial-waiver" or "full-waiver") ? 4 : 1;
		results.Add(route, await FeeCollectionRequestBenchmark.MeasureAsync(output, route, request, expected, concurrency));
	}

	private static ApplyFeeWaiverInput Waiver(Payer payer, decimal? amount) => new()
	{
		SourceType = "Charge", SourceId = payer.ChargeId, Amount = amount,
		Reason = "Synthetic benchmark", IdempotencyKey = Guid.NewGuid().ToString("N")
	};

	private async Task<List<Payer>> SeedRosterAsync(int count, Guid feeHeadId)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var year = Factory.SeededAcademicYearId;
		var head = await services.GetRequiredService<IRepository<FeeHead, Guid>>().GetAsync(feeHeadId);
		var policy = new CollectionPolicy(Guid.NewGuid(), TenantId, year, new CollectionPolicySnapshot
		{
			PolicyName = "Performance collection", PolicyCode = "FEE-PERF", Status = CollectionPolicyStatus.Active,
			AllocationBasis = CollectionAllocationBasis.Installment, ReceiptGrouping = CollectionReceiptGrouping.Combined,
			EnableLateFee = true, ApplyLateFeeToAllFeeHeads = true, LateFeeType = LateFeeCalculationType.Flat,
			FlatAmount = 75m, EnableWaiver = true, EnableChargeWaiver = true,
			AllowOnlineCollection = true, LateFeeIncomeCategoryId = head.IncomeCategoryId
		}.ToUpdateModel());
		var version = new FinancePolicyVersion(Guid.NewGuid(), TenantId, "collection", policy.Id, year,
			policy.Version, policy.PolicyName, policy.Status.ToString(), policy.ToSnapshot().Serialize(), "created", "Performance fixture");
		await services.GetRequiredService<IRepository<CollectionPolicy, Guid>>().InsertAsync(policy);
		await services.GetRequiredService<IRepository<FinancePolicyVersion, Guid>>().InsertAsync(version);
		var students = new List<Student>();
		var assignments = new List<StudentFeeStructure>();
		var dues = new List<DueFee>();
		var charges = new List<Charge>();
		var payers = new List<Payer>();
		var structureId = Guid.NewGuid();
		var firstDate = DateTime.UtcNow.Date.AddMonths(-6);
		for (var index = 0; index < count; index++)
		{
			var student = new Student(Guid.NewGuid(), TenantId, $"FeePerfRoster{index:D4}", null, "Synthetic",
				year, Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId,
				Factory.SeededStandardId, Factory.SeededDivisionId, status: StudentLifeCycleStatusEnum.Enrolled);
			students.Add(student);
			var assignment = new StudentFeeStructure(Guid.NewGuid(), TenantId, student.Id, structureId, year,
				null, null, ConcessionFeeHeadScope.EntireFeeStructure, [], collectionPolicyId: policy.Id, collectionPolicyVersionId: version.Id);
			assignments.Add(assignment);
			var firstDueId = Guid.NewGuid();
			for (var month = 0; month < 12; month++)
			{
				var date = firstDate.AddMonths(month);
				var due = new DueFee(month == 0 ? firstDueId : Guid.NewGuid(), TenantId, student.Id, feeHeadId,
					(MonthEnum)(date.Month - 1), date.Year, false, 1000m, date);
				due.BindAssignment(assignment.Id);
				dues.Add(due);
			}
			var charge = new Charge(Guid.NewGuid(), TenantId, year, Guid.NewGuid(), "Synthetic charge", Guid.NewGuid(), student.Id,
				Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededStandardId, Factory.SeededDivisionId,
				"Synthetic charge", 100m, DateTimeOffset.UtcNow.AddDays(1), ChargePriority.Medium, ChargeStatus.Approved, Guid.NewGuid());
			charge.SetAccountingSnapshot(head.IncomeCategoryId);
			charges.Add(charge);
			payers.Add(new(student.Id, firstDueId, charge.Id));
		}
		await services.GetRequiredService<IRepository<Student, Guid>>().InsertManyAsync(students);
		await services.GetRequiredService<IRepository<StudentFeeStructure, Guid>>().InsertManyAsync(assignments);
		await services.GetRequiredService<IDueFeeRepository>().InsertManyAsync(dues);
		await services.GetRequiredService<IRepository<Charge, Guid>>().InsertManyAsync(charges);
		await uow.CompleteAsync();
		return payers;
	}
}

internal static class FeeCollectionRequestBenchmark
{
	internal const int Samples = 20;
	private sealed record Sample(double Elapsed, double? App, double? Db, double? Auth);

	internal static async Task<double> MeasureAsync(ITestOutputHelper output, string route,
		Func<int, Task<HttpResponseMessage>> request, HttpStatusCode expected, int concurrency = 1)
	{
		async Task<Sample> SampleAsync(int index)
		{
			var started = Stopwatch.GetTimestamp();
			using var response = await request(index);
			_ = await response.Content.ReadAsByteArrayAsync();
			var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
			response.StatusCode.ShouldBe(expected, route);
			var timings = new Dictionary<string, double>(StringComparer.Ordinal);
			if (response.Headers.TryGetValues("Server-Timing", out var headers))
				foreach (var header in headers.SelectMany(value => value.Split(',')))
				{
					var parts = header.Trim().Split(";dur=", 2, StringSplitOptions.None);
					if (parts.Length == 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
						timings[parts[0]] = ms;
				}
			double? Metric(string name) => timings.TryGetValue(name, out var value) ? value : null;
			return new(elapsed, Metric("app"), Metric("db"), Metric("auth"));
		}

		var first = await SampleAsync(0);
		output.WriteLine($"{route} first-request={first.Elapsed:F1}ms, db={first.Db:F1}ms");
		var samples = new Sample[Samples];
		for (var offset = 0; offset < Samples; offset += concurrency)
		{
			var batch = await Task.WhenAll(Enumerable.Range(offset + 1, Math.Min(concurrency, Samples - offset)).Select(SampleAsync));
			batch.CopyTo(samples, offset);
		}
		var duration = samples.Select(sample => sample.Elapsed).ToArray();
		Array.Sort(duration);
		double Percentile(double p) => duration[(int)Math.Ceiling(duration.Length * p) - 1];
		string MetricP95(Func<Sample, double?> select)
		{
			var values = samples.Select(select).OfType<double>().Order().ToArray();
			return values.Length == 0 ? "unavailable" : $"{values[(int)Math.Ceiling(values.Length * .95) - 1]:F1}ms";
		}
		output.WriteLine($"{route}: n={Samples}, concurrency={concurrency}, errors=0, p50={Percentile(.5):F1}ms, p95={Percentile(.95):F1}ms, p99={Percentile(.99):F1}ms, app-p95={MetricP95(s => s.App)}, db-p95={MetricP95(s => s.Db)}, auth-p95={MetricP95(s => s.Auth)}");
		return Percentile(.95);
	}
}
