using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShikshaMitra.Communication;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.HttpApi.Tests.Students.Enrollment;

public sealed class AdmissionWorklistPerformanceFactAttribute : FactAttribute
{
	public AdmissionWorklistPerformanceFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AdmissionWorklistPerformanceFactory.ConnectionVariable)))
			Skip = "Set ADMISSION_WORKLIST_TEST_POSTGRES to a fresh loopback admission_worklist_tests_* database.";
	}
}

public sealed class AdmissionWorklistPerformanceFactory : ShikshaMitraApiTestFactory
{
	public const string ConnectionVariable = "ADMISSION_WORKLIST_TEST_POSTGRES";
	public AdmissionWorklistCommandMetrics Metrics { get; } = new();
	private string? fixtureConnectionString;
	protected override bool IncludeHrFixtures => false;
	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
		{
			["ConnectionStrings:Default"] = Environment.GetEnvironmentVariable(ConnectionVariable)
		}));
	}

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable));
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") || connection.Database == null ||
			!Regex.IsMatch(connection.Database, "^admission_worklist_tests_[a-z0-9_]{1,32}$"))
			throw new InvalidOperationException("Only a fresh loopback admission_worklist_tests_* database is allowed.");
		using (var admin = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connection.ConnectionString) { Database = "postgres" }.ConnectionString))
		{
			admin.Open();
			using var exists = new NpgsqlCommand("SELECT count(*) FROM pg_database WHERE datname = @name", admin);
			exists.Parameters.AddWithValue("name", connection.Database);
			if ((long)exists.ExecuteScalar()! != 0) throw new InvalidOperationException("Refusing to reset an existing database.");
			using var create = new NpgsqlCommand($"CREATE DATABASE \"{connection.Database}\"", admin);
			create.ExecuteNonQuery();
		}
		services.Configure<AbpDbContextOptions>(options => options.Configure(context =>
			UseTestPostgres(context, connection.ConnectionString).AddInterceptors(Metrics)));
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var database = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(connection.ConnectionString).Options);
		database.GetService<IRelationalDatabaseCreator>().CreateTables();
		fixtureConnectionString = connection.ConnectionString;
	}

	internal async Task AnalyzeFixtureAsync()
	{
		// A newly seeded synthetic database needs representative planner statistics before timing queries.
		await using var connection = new NpgsqlConnection(fixtureConnectionString ?? throw new InvalidOperationException("Benchmark database has not been created."));
		await connection.OpenAsync();
		await using var analyze = new NpgsqlCommand("ANALYZE", connection) { CommandTimeout = 120 };
		await analyze.ExecuteNonQueryAsync();
	}
}

public sealed class AdmissionWorklistCommandMetrics : DbCommandInterceptor
{
	private long count;
	public long Count => Interlocked.Read(ref count);
	private T Observe<T>(T result) { Interlocked.Increment(ref count); return result; }
	public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result) => Observe(result);
	public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default) => ValueTask.FromResult(Observe(result));
	public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result) => Observe(result);
	public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default) => ValueTask.FromResult(Observe(result));
	public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result) => Observe(result);
	public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default) => ValueTask.FromResult(Observe(result));
}

public class AdmissionWorklistPerformancePostgres_Tests
{
	private const string Root = "/api/student/enrollment/admissions";
	private const int Samples = 20;
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
	private sealed record SeedRow(Guid Inquiry, Guid Applicant, Guid Family, Guid? Application, Guid? Note);
	private sealed record Fixture(Guid Cycle, Guid Offering, Guid Inquiry, Guid Applicant, Guid Application, List<SeedRow> Rows);
	private sealed record Measurement(double Ms, double? DbMs, long Queries, int Status, string? Error);

	[AdmissionWorklistPerformanceFact]
	public async Task Measure_staff_worklist_and_applicant_reads_and_writes()
	{
		using var factory = new AdmissionWorklistPerformanceFactory();
		using var client = factory.CreateClient();
		var extendedOnly = Environment.GetEnvironmentVariable("ADMISSION_WORKLIST_EXTENDED_ONLY") == "1";
		var fixture = await SeedAsync(factory, extendedOnly);
		await factory.AnalyzeFixtureAsync();
		if (extendedOnly)
		{
			Exception? contractFailure = null;
			try { await VerifyReadContractsAsync(factory, fixture, extendedOnly: true); }
			catch (Exception exception)
			{
				contractFailure = exception;
				Console.WriteLine($"ADMISSION_PERF_CONTRACTS failed: {exception.Message}");
			}
			await MeasureExtendedAsync(factory, client, fixture);
			contractFailure.ShouldBeNull();
			return;
		}
		var inquiry = $"{Root}/inquiries/{fixture.Inquiry}";
		var applicant = $"{Root}/applicants/{fixture.Applicant}";
		var app = $"{Root}/applications/{fixture.Application}";
		var year = factory.SeededAcademicYearId;
		var scenarios = new (string Name, Func<Task<HttpResponseMessage>> Send)[]
		{
			("GET inquiries", () => client.GetAsync($"{Root}/inquiries?academicYearId={year}&maxResultCount=25&isTransferred=false")),
			("GET inquiries filtered", () => client.GetAsync($"{Root}/inquiries?academicYearId={year}&search=Benchmark&maxResultCount=25")),
			("GET inquiries/export", () => client.GetAsync($"{Root}/inquiries/export?academicYearId={year}")),
			("GET inquiry detail", () => client.GetAsync(inquiry)),
			("GET sibling-matches", () => client.GetAsync(inquiry + "/sibling-matches")),
			("GET inquiry timeline", () => client.GetAsync(inquiry + "/timeline")),
			("GET capture-catalogue", () => client.GetAsync($"{Root}/inquiries/capture-catalogue?academicYearId={year}")),
			("GET capture-context", () => client.GetAsync($"{Root}/inquiries/capture-context/{fixture.Offering}")),
			("GET inquiry management", () => client.GetAsync(inquiry + "/management")),
			("POST duplicate-check", () => client.PostAsJsonAsync($"{Root}/inquiries/duplicate-check", new AdmissionInquiryDuplicateCheckInput { AdmissionCycleId = fixture.Cycle, ApplicantName = "Benchmark 0 Patel", GuardianPhone = "9000000000", GuardianEmail = "benchmark0@example.invalid", ApplicantDateOfBirth = new DateTime(2015, 1, 1) }, Json)),
			("GET pipeline", () => client.GetAsync($"{Root}/applications/pipeline?academicYearId={year}&maxResultCount=25")),
			("GET pipeline/options", () => client.GetAsync($"{Root}/applications/pipeline/options?academicYearId={year}")),
			("GET application/follow-ups", () => client.GetAsync(app + "/follow-ups")),
			("GET applicant 360", () => client.GetAsync(applicant)),
			("GET applicant activities", () => client.GetAsync(applicant + "/activities")),
			("GET applicant notes", () => client.GetAsync(applicant + "/notes")),
			("GET activities/applicant", () => client.GetAsync($"{Root}/activities/applicant/{fixture.Applicant}")),
			("GET activities/application", () => client.GetAsync($"{Root}/activities/application/{fixture.Application}")),
			("POST inquiry contacted", () => client.PostAsync(inquiry + "/contacted", null)),
			("POST applicant note", () => client.PostAsJsonAsync(applicant + "/notes", new CreateAdmissionNoteDto { Text = "Synthetic benchmark note" }, Json)),
		};
		var failures = new List<string>();
		var slow = new List<string>();
		foreach (var scenario in scenarios)
		{
			var first = await MeasureAsync(factory, scenario.Send);
			var rows = new List<Measurement>();
			for (var sample = 0; sample < Samples; sample++) rows.Add(await MeasureAsync(factory, scenario.Send));
			if (Report(scenario.Name, first, rows) >= 1000) slow.Add(scenario.Name);
			if (first.Status is < 200 or >= 300 || rows.Any(row => row.Status is < 200 or >= 300)) failures.Add(scenario.Name);
		}
		var concurrent = new List<Measurement>();
		var concurrentStartCount = factory.Metrics.Count;
		for (var batch = 0; batch < Samples / 4; batch++)
			concurrent.AddRange(await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => MeasureAsync(factory, scenarios[0].Send))));
		if (Report("GET inquiries (concurrency 4)", concurrent[0], concurrent,
			(double)(factory.Metrics.Count - concurrentStartCount) / concurrent.Count) >= 1000) slow.Add("concurrent inquiries");
		if (concurrent.Any(row => row.Status is < 200 or >= 300)) failures.Add("concurrent inquiries");
		failures.ShouldBeEmpty("Only successful HTTP requests qualify as performance evidence.");
		await VerifyReadContractsAsync(factory, fixture);
		if (Environment.GetEnvironmentVariable("ADMISSION_WORKLIST_REQUIRE_TARGET") == "1")
			slow.ShouldBeEmpty("Every measured scenario must have p95 below 1000 ms.");
	}

	private static async Task<Measurement> MeasureAsync(AdmissionWorklistPerformanceFactory factory, Func<Task<HttpResponseMessage>> send)
	{
		var startCount = factory.Metrics.Count;
		var clock = Stopwatch.StartNew();
		using var response = await send();
		var body = await response.Content.ReadAsByteArrayAsync();
		clock.Stop();
		var timing = response.Headers.TryGetValues("Server-Timing", out var headers) ? string.Join(",", headers) : "";
		var match = Regex.Match(timing, @"(?:^|,\s*)db;dur=(\d+(?:\.\d+)?)");
		var db = match.Success ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : (double?)null;
		string? error = null;
		if (!response.IsSuccessStatusCode && body.Length > 0 && response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
		{
			using var document = JsonDocument.Parse(body);
			var payload = document.RootElement;
			if (payload.TryGetProperty("error", out var wrapped)) payload = wrapped;
			if (payload.ValueKind == JsonValueKind.Object)
				error = string.Join(" ", new[] { "code", "message", "detail", "title" }.Select(key =>
					payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null).Where(value => value != null));
		}
		return new(clock.Elapsed.TotalMilliseconds, db, factory.Metrics.Count - startCount, (int)response.StatusCode, error);
	}

	private static double Report(string name, Measurement first, List<Measurement> rows, double? concurrentQueryMean = null)
	{
		var sorted = rows.Select(row => row.Ms).OrderBy(value => value).ToArray();
		double Percentile(double p) => sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1)];
		Console.WriteLine("ADMISSION_PERF " + JsonSerializer.Serialize(new { name, samples = rows.Count, firstMs = first.Ms, firstStatus = first.Status, p50 = Percentile(.5), p95 = Percentile(.95), p99 = Percentile(.99), dbMean = rows.Average(row => row.DbMs), queryMean = concurrentQueryMean ?? rows.Average(row => row.Queries), statuses = rows.GroupBy(row => row.Status).ToDictionary(group => group.Key, group => group.Count()) }, Json));
		return Percentile(.95);
	}

	private static async Task VerifyReadContractsAsync(AdmissionWorklistPerformanceFactory factory, Fixture fixture, bool extendedOnly = false)
	{
		using var client = factory.CreateClient();
		var applicant = $"{Root}/applicants/{fixture.Applicant}";
		var inquiryList = $"{Root}/inquiries?academicYearId={factory.SeededAcademicYearId}&admissionOfferingId={fixture.Offering}&maxResultCount=25&isTransferred=false";
		using var list = await client.GetAsync(inquiryList);
		list.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var listBody = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
		listBody.RootElement.GetProperty("data").GetProperty("totalCount").GetInt64().ShouldBe(extendedOnly ? 141 : 120);
		listBody.RootElement.GetProperty("data").GetProperty("items").GetArrayLength().ShouldBe(25);
		using var export = await client.GetAsync($"{Root}/inquiries/export?academicYearId={factory.SeededAcademicYearId}&admissionOfferingId={fixture.Offering}");
		export.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await export.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length.ShouldBe(extendedOnly ? 262 : 241);
		using var allDetails = await client.GetAsync(applicant);
		allDetails.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var allDetailsBody = JsonDocument.Parse(await allDetails.Content.ReadAsStringAsync());
		var data = allDetailsBody.RootElement.GetProperty("data");
		data.GetProperty("applications").GetArrayLength().ShouldBe(1);
		data.GetProperty("applications")[0].GetProperty("stages").GetArrayLength().ShouldBe(1);
		data.GetProperty("notes").GetArrayLength().ShouldBeGreaterThanOrEqualTo(1);
		if (extendedOnly)
		{
			using var siblingMatches = await client.GetAsync($"{Root}/inquiries/{fixture.Rows[240].Inquiry}/sibling-matches");
			siblingMatches.StatusCode.ShouldBe(HttpStatusCode.OK);
			using var siblingBody = JsonDocument.Parse(await siblingMatches.Content.ReadAsStringAsync());
			siblingBody.RootElement.GetProperty("data").GetProperty("matches").EnumerateArray()
				.Any(match => match.GetProperty("applicantId").GetGuid() == fixture.Rows[0].Applicant && match.GetProperty("canLinkFamily").GetBoolean()).ShouldBeTrue();
		}
		using var limited = factory.CreateClient();
		limited.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			Permissions.AdmissionApplicants.View);
		using var limitedDetails = await limited.GetAsync(applicant);
		limitedDetails.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var limitedBody = JsonDocument.Parse(await limitedDetails.Content.ReadAsStringAsync());
		// NotesView is intentionally an alias for Applicant View; retain the existing read contract.
		limitedBody.RootElement.GetProperty("data").GetProperty("notes").GetArrayLength().ShouldBe(data.GetProperty("notes").GetArrayLength());
		using var allowedNotes = await limited.GetAsync(applicant + "/notes");
		allowedNotes.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var deniedNoteWrite = await limited.PostAsJsonAsync(applicant + "/notes", new CreateAdmissionNoteDto { Text = "Denied synthetic note" }, Json);
		deniedNoteWrite.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var deniedPipeline = await limited.GetAsync($"{Root}/applications/pipeline");
		deniedPipeline.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var deniedInquiries = await limited.GetAsync(inquiryList);
		deniedInquiries.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var inquiryOnly = factory.CreateClient();
		inquiryOnly.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, Permissions.AdmissionInquiries.View);
		using var deniedNotes = await inquiryOnly.GetAsync(applicant + "/notes");
		deniedNotes.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var missingApplicant = await client.GetAsync($"{Root}/applicants/{Guid.NewGuid()}");
		missingApplicant.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		using var outsideScope = factory.CreateClient();
		outsideScope.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		using var outsideApplicant = await outsideScope.GetAsync(applicant);
		outsideApplicant.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		using var outsideList = await outsideScope.GetAsync(inquiryList);
		outsideList.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var outsideListBody = JsonDocument.Parse(await outsideList.Content.ReadAsStringAsync());
		outsideListBody.RootElement.GetProperty("data").GetProperty("totalCount").GetInt64().ShouldBe(0);
		using var foreignTenant = factory.CreateClient();
		foreignTenant.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, Guid.NewGuid().ToString());
		using var foreignApplicant = await foreignTenant.GetAsync(applicant);
		foreignApplicant.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		using var foreignInquiry = await foreignTenant.GetAsync($"{Root}/inquiries/{fixture.Inquiry}");
		foreignInquiry.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		using var anonymous = factory.CreateClient();
		anonymous.DefaultRequestHeaders.Add("X-Skip-Auth", "true");
		using var deniedAnonymous = await anonymous.GetAsync(inquiryList);
		deniedAnonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		Console.WriteLine("ADMISSION_PERF_CONTRACTS passed: inquiry pagination, CSV, applicant stage and notes, permission checks, missing applicant, outside scope, unknown tenant, anonymous access");
	}

	private sealed record WriteState(string InquiryStamp, string ManagementStamp, Guid? FollowUpId, string? FollowUpStamp);

	private static async Task<WriteState> ReadWriteStateAsync(AdmissionWorklistPerformanceFactory factory, Guid id)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var inquiryStamp = await db.Set<AdmissionInquiry>().Where(row => row.Id == id).Select(row => row.ConcurrencyStamp).SingleAsync();
		var managementStamp = await db.Set<AdmissionInquiryManagement>().Where(row => row.InquiryId == id).Select(row => row.ConcurrencyStamp).SingleAsync();
		var followUp = await db.Set<AdmissionInquiryFollowUp>().Where(row => row.InquiryId == id && row.Status == AdmissionInquiryFollowUpStatus.Scheduled)
			.OrderBy(row => row.ScheduledAt).Select(row => new { row.Id, row.ConcurrencyStamp }).FirstOrDefaultAsync();
		return new(inquiryStamp, managementStamp, followUp?.Id, followUp?.ConcurrencyStamp);
	}

	private static async Task MeasureExtendedAsync(AdmissionWorklistPerformanceFactory factory, HttpClient client, Fixture fixture)
	{
		var failures = new List<string>();
		var slow = new List<string>();
		string Inquiry(int index) => $"{Root}/inquiries/{fixture.Rows[index].Inquiry}";
		string Application(int index) => $"{Root}/applications/{fixture.Rows[index].Application}";
		string Applicant(int index) => $"{Root}/applicants/{fixture.Rows[index].Applicant}";
		Task<WriteState> State(int index) => ReadWriteStateAsync(factory, fixture.Rows[index].Inquiry);
		Task<Func<Task<HttpResponseMessage>>> Ready(Func<Task<HttpResponseMessage>> send) => Task.FromResult(send);
		async Task Run(string name, Func<int, Task<Func<Task<HttpResponseMessage>>>> prepare, bool retired = false)
		{
			var rows = new List<Measurement>();
			try
			{
				var first = await MeasureAsync(factory, await prepare(0));
				for (var index = 1; index <= Samples; index++) rows.Add(await MeasureAsync(factory, await prepare(index)));
				if (Report(name, first, rows) >= 1000) slow.Add(name);
				if (first.Error != null) Console.WriteLine($"ADMISSION_PERF_FIRST_ERROR {name}: {first.Error}");
				if (retired ? first.Status is < 400 or >= 500 || rows.Any(row => row.Status is < 400 or >= 500) :
					first.Status is < 200 or >= 300 || rows.Any(row => row.Status is < 200 or >= 300)) failures.Add(name);
			}
			catch (Exception exception)
			{
				Console.WriteLine($"ADMISSION_PERF_FIXTURE_FAILURE {name}: {exception.GetType().Name}");
				failures.Add(name);
			}
		}

		await Run("GET inquiries/counsellors", _ => Ready(() => client.GetAsync($"{Root}/inquiries/counsellors?admissionOfferingId={fixture.Offering}")));
		await Run("POST inquiry assign (retired)", index => Ready(() => client.PostAsJsonAsync(Inquiry(index) + "/assign", new AssignAdmissionCounsellorDto(), Json)), retired: true);
		await Run("POST inquiries bulk/assign (retired)", index => Ready(() => client.PostAsJsonAsync($"{Root}/inquiries/bulk/assign", new BulkAssignAdmissionInquiriesDto { InquiryIds = [fixture.Rows[index].Inquiry] }, Json)), retired: true);
		await Run("POST inquiry create", index => Ready(() => client.PostAsJsonAsync($"{Root}/inquiries", new CreateAdmissionInquiryDto
		{
			AdmissionCycleId = fixture.Cycle, AdmissionOfferingId = fixture.Offering, BoardId = factory.SeededBoardId,
			MediumId = factory.SeededMediumId, StandardId = factory.SeededStandardId, ApplicantFirstName = $"Synthetic child {index}", ApplicantLastName = "Shah",
			ApplicantName = $"Synthetic child {index} Shah", ApplicantDateOfBirth = new DateTime(2015, 1, 1),
			GuardianFirstName = "Synthetic parent", GuardianLastName = "Shah", GuardianPhone = $"9200000{index:000}", Phone = $"9200000{index:000}",
			GuardianEmail = $"new{index}@example.invalid", Email = $"new{index}@example.invalid", ParentRelationship = "father"
		}, Json)));
		await Run("PUT inquiry update", async index =>
		{
			var state = await State(index);
			return () => client.PutAsJsonAsync(Inquiry(index), new UpdateAdmissionInquiryDto { ApplicantName = $"Benchmark {index} Patel", Phone = $"9{index:000000000}", Email = $"benchmark{index}@example.invalid", Source = AdmissionInquirySource.WalkIn, SourceDetail = "Updated synthetic inquiry", ConcurrencyStamp = state.InquiryStamp }, Json);
		});
		await Run("POST inquiry confirm-family", async index =>
		{
			var state = await State(240 + index);
			return () => client.PostAsJsonAsync(Inquiry(240 + index) + "/confirm-family", new ConfirmAdmissionInquiryFamilyDto { ExistingFamilyId = fixture.Rows[index].Family, ExistingParentApplicantId = fixture.Rows[index].Applicant, FamilyLinkOnly = true, ConcurrencyStamp = state.InquiryStamp }, Json);
		});
		await Run("POST inquiry confirm-offering", async index =>
		{
			var state = await State(261 + index);
			return () => client.PostAsJsonAsync(Inquiry(261 + index) + "/confirm-offering", new ConfirmAdmissionInquiryOfferingDto { OfferingId = fixture.Offering, ConcurrencyStamp = state.InquiryStamp }, Json);
		});
		await Run("POST inquiry communications draft", index => Ready(() => client.PostAsJsonAsync(Inquiry(index) + "/communications", new CreateAdmissionInquiryCommunicationDto { Title = "Synthetic follow-up", Subject = "Admission inquiry", Body = "Synthetic message for draft benchmark.", Channels = [CommunicationChannelType.Email], PublishImmediately = false }, Json)));
		await Run("POST management/contact", async index =>
		{
			var state = await State(index);
			return () => client.PostAsJsonAsync(Inquiry(index) + "/management/contact", new RecordAdmissionInquiryContactDto { ConcurrencyStamp = state.ManagementStamp, Channel = "PHONE", Direction = "OUTBOUND", Outcome = "CONNECTED", Note = "Synthetic contact" }, Json);
		});
		async Task<Func<Task<HttpResponseMessage>>> Schedule(int index, string path)
		{
			var state = await State(index);
			return () => client.PostAsJsonAsync(path, new ScheduleAdmissionInquiryFollowUpDto { ConcurrencyStamp = state.ManagementStamp, ScheduledAt = DateTimeOffset.UtcNow.AddDays(2), Purpose = "Synthetic follow-up" }, Json);
		}
		async Task<Func<Task<HttpResponseMessage>>> Finish(int index, string path, bool cancel)
		{
			var state = await State(index);
			if (state.FollowUpId == null) throw new InvalidOperationException("Missing prepared follow-up.");
			return () => client.PostAsJsonAsync($"{path}/{state.FollowUpId}/{(cancel ? "cancel" : "complete")}", new CompleteAdmissionInquiryFollowUpDto { ConcurrencyStamp = state.ManagementStamp, FollowUpConcurrencyStamp = state.FollowUpStamp!, Note = "Synthetic follow-up outcome" }, Json);
		}
		await Run("POST management/follow-ups", index => Schedule(index, Inquiry(index) + "/management/follow-ups"));
		await Run("POST management/follow-ups/complete", index => Finish(index, Inquiry(index) + "/management/follow-ups", false));
		await Run("POST management/follow-ups/cancel", index => Finish(index, Inquiry(index) + "/management/follow-ups", true));
		await Run("POST management/follow-up-notes", async index =>
		{
			var state = await State(index);
			return () => client.PostAsJsonAsync(Inquiry(index) + "/management/follow-up-notes", new RecordAdmissionInquiryFollowUpNoteDto { ConcurrencyStamp = state.ManagementStamp, InquiryConcurrencyStamp = state.InquiryStamp, Note = "Synthetic reminder", Status = AdmissionInquiryStatus.New, ReminderAt = DateTimeOffset.UtcNow.AddDays(2) }, Json);
		});
		await Run("POST management/qualification", async index =>
		{
			var state = await State(index);
			return () => client.PostAsJsonAsync(Inquiry(index) + "/management/qualification", new QualifyAdmissionInquiryDto { ConcurrencyStamp = state.ManagementStamp, Outcome = AdmissionInquiryQualificationOutcome.NotInterested, ReasonCode = "OTHER", Reason = "Synthetic qualification" }, Json);
		});
		await Run("POST management/reopen", async index =>
		{
			var state = await State(index);
			return () => client.PostAsJsonAsync(Inquiry(index) + "/management/reopen", new ReopenAdmissionInquiryDto { ConcurrencyStamp = state.ManagementStamp, Reason = "Synthetic reopening" }, Json);
		});
		await Run("POST inquiry status", index => Ready(() => client.PostAsync(Inquiry(index) + "/status?status=Interested", null)));
		await Run("POST applications/start", index => Ready(() => client.PostAsync($"{Root}/applications/start?applicantId={fixture.Rows[index].Applicant}&offeringId={fixture.Offering}&inquiryId={fixture.Rows[index].Inquiry}", null)));
		await Run("POST applicants/applications/start", index => Ready(() => client.PostAsync($"{Applicant(21 + index)}/applications/start?offeringId={fixture.Offering}&inquiryId={fixture.Rows[21 + index].Inquiry}", null)));
		await Run("POST application/follow-ups", index => Schedule(120 + index, Application(120 + index) + "/follow-ups"));
		await Run("POST application/follow-ups/complete", index => Finish(120 + index, Application(120 + index) + "/follow-ups", false));
		await Run("POST application/follow-ups/cancel", index => Finish(120 + index, Application(120 + index) + "/follow-ups", true));
		await Run("PUT applicant profile", index => Ready(() => client.PutAsJsonAsync(Applicant(120 + index) + "/profile", new UpdateAdmissionApplicantProfileDto { FirstName = $"Updated child {index}", LastName = "Patel", DateOfBirth = new DateTime(2015, 1, 1), Gender = "Male" }, Json)));
		await Run("PUT applicant note", index => Ready(() => client.PutAsJsonAsync(Applicant(120 + index) + $"/notes/{fixture.Rows[120 + index].Note}", new UpdateAdmissionNoteDto { Text = "Updated synthetic note" }, Json)));
		failures.ShouldBeEmpty("Only successful API operations and the expected retired assignment denials qualify.");
		await VerifyWriteContractsAsync(factory, fixture);
		if (Environment.GetEnvironmentVariable("ADMISSION_WORKLIST_REQUIRE_TARGET") == "1") slow.ShouldBeEmpty();
	}

	private static async Task VerifyWriteContractsAsync(AdmissionWorklistPerformanceFactory factory, Fixture fixture)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var inquiryIds = fixture.Rows.Select(row => row.Inquiry).ToArray();
		var inquiries = await db.Set<AdmissionInquiry>().Where(row => inquiryIds.Contains(row.Id))
			.Select(row => new { row.Id, row.FamilyId, row.ApplicantId, row.AdmissionOfferingId, row.Status }).ToDictionaryAsync(row => row.Id);
		for (var index = 0; index <= Samples; index++)
		{
			var linked = inquiries[fixture.Rows[240 + index].Inquiry];
			linked.FamilyId.ShouldBe(fixture.Rows[index].Family);
			linked.ApplicantId.ShouldBe(fixture.Rows[240 + index].Applicant);
			inquiries[fixture.Rows[261 + index].Inquiry].AdmissionOfferingId.ShouldBe(fixture.Offering);
			inquiries[fixture.Rows[index].Inquiry].Status.ShouldBe(AdmissionInquiryStatus.ApplicationStarted);
			inquiries[fixture.Rows[21 + index].Inquiry].Status.ShouldBe(AdmissionInquiryStatus.ApplicationStarted);
		}
		(await db.Set<AdmissionInquiry>().CountAsync(row => row.AdmissionCycleId == fixture.Cycle && row.ApplicantName.StartsWith("Synthetic child"))).ShouldBe(Samples + 1);
		var startedApplicantIds = fixture.Rows.Take((Samples + 1) * 2).Select(row => row.Applicant).ToArray();
		(await db.Set<AdmissionApplication>().CountAsync(row => startedApplicantIds.Contains(row.ApplicantId))).ShouldBe(startedApplicantIds.Length);
		var pipelineRows = fixture.Rows.Skip(120).Take(Samples + 1).ToArray();
		var pipelineInquiryIds = pipelineRows.Select(row => row.Inquiry).ToArray();
		var followUps = await db.Set<AdmissionInquiryFollowUp>().Where(row => pipelineInquiryIds.Contains(row.InquiryId)).ToListAsync();
		followUps.Count(row => row.Status == AdmissionInquiryFollowUpStatus.Completed).ShouldBe(Samples + 1);
		followUps.Count(row => row.Status == AdmissionInquiryFollowUpStatus.Cancelled).ShouldBe(Samples + 1);
		var noteIds = pipelineRows.Select(row => row.Note!.Value).ToArray();
		(await db.Set<AdmissionNote>().CountAsync(row => noteIds.Contains(row.Id) && row.Text == "Updated synthetic note")).ShouldBe(Samples + 1);
		var applicantIds = pipelineRows.Select(row => row.Applicant).ToArray();
		(await db.Set<AdmissionApplicant>().CountAsync(row => applicantIds.Contains(row.Id) && row.FirstName.StartsWith("Updated child"))).ShouldBe(Samples + 1);
		var communicationIds = fixture.Rows.Take(Samples + 1).Select(row => row.Inquiry).ToArray();
		(await db.Set<AdmissionActivity>().CountAsync(row => row.InquiryId.HasValue && communicationIds.Contains(row.InquiryId.Value) && row.ActivityType == "InquiryCommunicationDraftCreated")).ShouldBe(Samples + 1);
		Console.WriteLine("ADMISSION_PERF_WRITE_CONTRACTS passed: created inquiries, sibling linkage, confirmed offering, application handoff, completed/cancelled follow-ups, edited applicant and note, communication drafts");
	}

	private static async Task<Fixture> SeedAsync(AdmissionWorklistPerformanceFactory factory, bool extendedOnly)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var cycle = new AdmissionCycle(Guid.NewGuid(), tenantId, "Benchmark period", "BENCHMARK", factory.SeededAcademicYearId, DateTime.UtcNow.Date.AddDays(-5), DateTime.UtcNow.Date.AddDays(60));
		cycle.Publish(null, DateTime.UtcNow);
		var workflow = new AdmissionWorkflowDefinition(Guid.NewGuid(), tenantId, "Benchmark workflow", "BENCHMARK_WORKFLOW");
		workflow.Publish(null);
		var form = new AdmissionFormDefinition(Guid.NewGuid(), tenantId, "Benchmark registration", "BENCHMARK_REG", AdmissionFormLayoutType.SinglePage);
		form.Publish(null);
		var inquiryForm = new AdmissionFormDefinition(Guid.NewGuid(), tenantId, "Benchmark inquiry", "BENCHMARK_INQ", AdmissionFormLayoutType.SinglePage, purpose: AdmissionFormPurpose.Inquiry);
		inquiryForm.Publish(null);
		var offering = new AdmissionOffering(Guid.NewGuid(), tenantId, cycle.Id, null, factory.SeededBoardId, factory.SeededMediumId, factory.SeededMediumStageId, factory.SeededStandardId, "BENCHMARK_OFFERING", true, null, null);
		offering.ConfigureReferences(workflow.Id, inquiryForm.Id, form.Id);
		var definition = new AdmissionWorkflowStageDefinition(Guid.NewGuid(), workflow.Id, "FORM", "Registration", AdmissionWorkflowStageType.Form, 0, true, false, null, null, isEntryStage: true);
		db.AddRange(cycle, workflow, form, inquiryForm, offering, definition);
		Guid selectedInquiry = default, selectedApplicant = default, selectedApplication = default;
		var seededRows = new List<SeedRow>();
		for (var index = 0; index < (extendedOnly ? 282 : 240); index++)
		{
			var family = new AdmissionFamily(Guid.NewGuid(), tenantId, $"BENCH-FAM-{index}");
			var contactIndex = index is >= 240 and < 261 ? index - 240 : index;
			var phone = $"9{contactIndex:000000000}";
			var email = $"benchmark{contactIndex}@example.invalid";
			var guardian = new AdmissionGuardian(Guid.NewGuid(), tenantId, family.Id, "Synthetic parent", "Patel", phone, email, AdmissionGuardianRelationship.Parent, true);
			family.SetPrimaryGuardian(guardian.Id);
			var applicant = new AdmissionApplicant(Guid.NewGuid(), tenantId, family.Id, $"Benchmark {index}", null, "Patel", new DateTime(2015, 1, 1), "Male", null, Guid.NewGuid());
			var inquiry = new AdmissionInquiry(Guid.NewGuid(), tenantId, $"BENCH-INQ-{index}", cycle.Id, index >= 261 ? null : offering.Id, $"Benchmark {index} Patel", phone, email, AdmissionInquirySource.WalkIn, "Synthetic benchmark");
			if (extendedOnly && index >= 261) inquiry.CreatorId = Guid.Parse(TestAuthHandler.TestUserId);
			inquiry.LinkIdentity(family.Id, applicant.Id);
			if (index < 261) inquiry.PinIntakeVersions(offering);
			var management = new AdmissionInquiryManagement(Guid.NewGuid(), tenantId, inquiry.Id, null, JsonSerializer.Serialize(new AdmissionInquiryPolicy { Version = 1, Enabled = true }), DateTime.UtcNow, 24, 5);
			db.AddRange(family, guardian, applicant, inquiry, management);
			db.Add(new AdmissionActivity(Guid.NewGuid(), tenantId, "InquiryCreated", "Synthetic inquiry", applicant.Id, inquiryId: inquiry.Id));
			if (extendedOnly && (index < 21 || index is >= 120 and < 141))
				db.Add(new AdmissionInquiryFollowUp(Guid.NewGuid(), tenantId, inquiry.Id, management.Id, null, DateTime.UtcNow.AddDays(1), "Prepared reminder"));
			if (index == 0) selectedInquiry = inquiry.Id;
			if (index < 120 || index >= 240)
			{
				if (extendedOnly && index is >= 21 and < 42) inquiry.SetStatus(AdmissionInquiryStatus.Interested);
				seededRows.Add(new(inquiry.Id, applicant.Id, family.Id, null, null));
				continue;
			}
			inquiry.SetStatus(AdmissionInquiryStatus.ApplicationStarted);
			var application = new AdmissionApplication(Guid.NewGuid(), tenantId, $"BENCH-APP-{index}", applicant.Id, inquiry.Id, cycle.Id, offering.Id, workflow.Id, form.Id);
			var runtime = new AdmissionApplicationWorkflowInstance(Guid.NewGuid(), tenantId, application.Id, workflow.Id);
			var stage = new AdmissionApplicationStageInstance(Guid.NewGuid(), tenantId, runtime.Id, definition.Id, "FORM", "Registration", AdmissionWorkflowStageType.Form, 0, true);
			application.SetCurrentStage(stage.Id);
			db.AddRange(application, runtime, stage);
			var note = new AdmissionNote(Guid.NewGuid(), tenantId, applicant.Id, "Synthetic note");
			db.Add(note);
			seededRows.Add(new(inquiry.Id, applicant.Id, family.Id, application.Id, note.Id));
			db.Add(new AdmissionActivity(Guid.NewGuid(), tenantId, "ApplicationStarted", "Synthetic application", applicant.Id, application.Id, inquiry.Id));
			if (index == 120) { selectedApplicant = applicant.Id; selectedApplication = application.Id; }
		}
		await uow.CompleteAsync();
		return new(cycle.Id, offering.Id, selectedInquiry, selectedApplicant, selectedApplication, seededRows);
	}
}
