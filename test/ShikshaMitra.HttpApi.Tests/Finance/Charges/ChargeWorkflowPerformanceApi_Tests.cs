using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.Charges.Dtos;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Finance.Charges;

public sealed class ChargeWorkflowPerformanceFactAttribute : FactAttribute
{
    public ChargeWorkflowPerformanceFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("CHARGE_PERF") != "1" ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CHARGE_PERF_TEST_POSTGRES")))
            Skip = "Set CHARGE_PERF=1 and supply an empty disposable loopback charges_perf_* PostgreSQL database.";
    }
}

[Collection(ChargePerformanceCollection.Name)]
[TestModule(TestTraits.Modules.Finance)]
public sealed partial class ChargeWorkflowPerformanceApi_Tests(ChargePerformanceApiTestFactory factory, ITestOutputHelper output)
    : ChargeApiTestsBase(factory), IClassFixture<ChargePerformanceApiTestFactory>
{
    private const int Samples = 20;
    private const int RosterSize = 500;
    private const int HistoricalBatches = 80;
    private const int HistoricalBatchSize = 50;
    private const int WriteBatchSize = 25;
    private readonly List<string> failures = [];
    private readonly record struct Sample(double Elapsed, double App, double Db, double DbOpen, long Queries, bool Success);

    [ChargeWorkflowPerformanceFact]
    public async Task Every_charge_route_on_postgres()
    {
        await EnsureDefaultTestUserHasTenantWideScopeAsync();
        using var reviewer = await CreateReviewerClientAsync();
        var reviewerId = Guid.Parse(reviewer.DefaultRequestHeaders.GetValues("X-Test-UserId").Single());
        var categoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: true);
        var autoCategoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: false);
        var data = await SeedAsync(categoryId, reviewerId);
        await factory.AnalyzeSeededDatabaseAsync();
        var year = Factory.SeededAcademicYearId;
        var list = $"{BaseUrl}?academicYearId={year}";
        var criteria = $"{list}&boardId={Factory.SeededBoardId}&educationMediumId={Factory.SeededMediumId}";
        output.WriteLine($"PostgreSQL TestServer; synthetic authentication; {RosterSize} students; " +
            $"{HistoricalBatches * HistoricalBatchSize} historical charge lines; " +
            $"{WriteBatchSize}-student writes; host-and-fixture-startup={factory.HostStartupMilliseconds:F1}ms.");

        await MeasureAsync("GET /api/charges (status tabs)", Client,
            i => Request(HttpMethod.Get, $"{criteria}&status={i % 4}&page=1&pageSize=20"), HttpStatusCode.OK, 4);
        await MeasureAsync("GET /api/charges (filtered, sorted)", Client,
            i => Request(HttpMethod.Get, $"{criteria}&status=1&search=ChargePerf&sortBy=paidStudentCount&sortOrder=desc&page={1 + i % 2}&pageSize=10"),
            HttpStatusCode.OK, 4);
        await MeasureAsync("GET /api/charges/category-options", Client,
            _ => Request(HttpMethod.Get, $"{BaseUrl}/category-options?academicYearId={year}"), HttpStatusCode.OK, 4);
        var eligible = $"{BaseUrl}/eligible-students?academicYearId={year}&boardId={Factory.SeededBoardId}" +
            $"&educationMediumId={Factory.SeededMediumId}&classIds={Factory.SeededStandardId}&chargeCategoryId={categoryId}";
        await MeasureAsync("GET /api/charges/eligible-students", Client,
            i => Request(HttpMethod.Get, $"{eligible}&page={1 + i % 4}&pageSize=25"), HttpStatusCode.OK, 4);
        await MeasureAsync("GET /api/charges/eligible-students (charged filter)", Client,
            i => Request(HttpMethod.Get, $"{eligible}&charged=true&search=ChargePerf&page={1 + i % 4}&pageSize=25"), HttpStatusCode.OK, 4);
        await MeasureAsync("GET /api/charges/lines", Client,
            i => Request(HttpMethod.Get, $"{BaseUrl}/lines?academicYearId={year}&page={1 + i % 4}&pageSize=100"),
            HttpStatusCode.OK, 4);
        await MeasureAsync("GET /api/charges/{id}", Client,
            i => Request(HttpMethod.Get, $"{BaseUrl}/{data.History[i]}"), HttpStatusCode.OK, 4);

        await MeasureAsync("POST /api/charges (pending)", Client,
            i => Request(HttpMethod.Post, list, CreateInput(data.Students, categoryId, i)), HttpStatusCode.OK);
        await MeasureAsync("POST /api/charges (automatic approval)", Client,
            i => Request(HttpMethod.Post, list, CreateInput(data.Students, autoCategoryId, i)), HttpStatusCode.OK);
        await MeasureAsync("PUT /api/charges/{id} (amount)", Client, async i =>
            JsonRequest(HttpMethod.Put, $"{BaseUrl}/{data.Update[i]}", new UpdateChargeRequest
            {
                ConcurrencyStamp = await GetConcurrencyStampAsync(data.Update[i]), Amount = 600m
            }), HttpStatusCode.OK);
        await MeasureAsync("PUT /api/charges/{id} (audience)", Client, async i =>
            JsonRequest(HttpMethod.Put, $"{BaseUrl}/{data.Update[i]}", new UpdateChargeRequest
            {
                ConcurrencyStamp = await GetConcurrencyStampAsync(data.Update[i]),
                Audience = Audience(data.Students.Skip(1 + i).Take(WriteBatchSize).ToArray())
            }), HttpStatusCode.OK);
        await MeasureAsync("POST /api/charges/{id}/approve", reviewer, async i =>
            JsonRequest(HttpMethod.Post, $"{BaseUrl}/{data.Approve[i]}/approve", new ApproveChargeRequest
            { ConcurrencyStamp = await GetConcurrencyStampAsync(data.Approve[i]) }), HttpStatusCode.OK);
        await MeasureAsync("POST /api/charges/{id}/reject", reviewer, async i =>
            JsonRequest(HttpMethod.Post, $"{BaseUrl}/{data.Reject[i]}/reject", new RejectChargeRequest
            { ConcurrencyStamp = await GetConcurrencyStampAsync(data.Reject[i]), RejectionReason = "Reject synthetic performance charge." }),
            HttpStatusCode.OK);
        await MeasureAsync("POST /api/charges/{id}/void", Client, async i =>
            JsonRequest(HttpMethod.Post, $"{BaseUrl}/{data.Cancel[i]}/void", new VoidChargeRequest
            { ConcurrencyStamp = await GetConcurrencyStampAsync(data.Cancel[i]), Reason = "Cancel uncollected synthetic performance charge." }),
            HttpStatusCode.OK);
        await MeasureAsync("DELETE /api/charges/{id}", Client,
            i => Request(HttpMethod.Delete, $"{BaseUrl}/{data.Delete[i]}"), HttpStatusCode.NoContent);

        using var anonymous = CreateAnonymousClient();
        (await anonymous.GetAsync(list)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        failures.ShouldBeEmpty();
    }

    private CreateChargeRequest CreateInput(Guid[] students, Guid category, int index) => new()
    {
        ChargeName = $"ChargePerf write {Guid.NewGuid():N}", ChargeCategoryId = category,
        PurposeDescription = "Synthetic charge benchmark", Amount = 500m, DueDate = DateTimeOffset.UtcNow.AddDays(30),
        Audience = Audience(students.Skip(index).Take(WriteBatchSize).ToArray())
    };

    private ChargeAudienceDto Audience(Guid[] students) => new()
    {
        Scope = new AcademicScopeDto
        {
            BoardId = Factory.SeededBoardId, EducationMediumId = Factory.SeededMediumId,
            ClassIds = [Factory.SeededStandardId], DivisionIds = [Factory.SeededDivisionId]
        },
        Selection = new StudentSelectionDto { Mode = StudentSelectionMode.Explicit, StudentIds = students.ToList() }
    };

    private static Task<HttpRequestMessage> Request(HttpMethod method, string url, object? body = null) =>
        Task.FromResult(body is null ? new HttpRequestMessage(method, url) : JsonRequest(method, url, body));

    private static HttpRequestMessage JsonRequest(HttpMethod method, string url, object body) =>
        new(method, url) { Content = JsonContent.Create(body, options: JsonOptions) };

    private async Task MeasureAsync(string label, HttpClient client, Func<int, Task<HttpRequestMessage>> prepare,
        HttpStatusCode expected, int concurrency = 1)
    {
        async Task<Sample> SendAsync(int index)
        {
            using var request = await prepare(index);
            var start = Stopwatch.GetTimestamp();
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead);
            var body = await response.Content.ReadAsByteArrayAsync();
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var timings = new Dictionary<string, double>(StringComparer.Ordinal);
            if (response.Headers.TryGetValues("Server-Timing", out var headers))
                foreach (var header in headers.SelectMany(value => value.Split(',')))
                {
                    var parts = header.Trim().Split(";dur=", 2, StringSplitOptions.None);
                    if (parts.Length == 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
                        timings[parts[0]] = ms;
                }
            var count = response.Headers.TryGetValues("X-Test-Db-Command-Count", out var counts) &&
                long.TryParse(counts.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var queries) ? queries : -1;
            var success = response.StatusCode == expected && count >= 0 && timings.ContainsKey("db") &&
                timings.ContainsKey("app") && timings.ContainsKey("db-open");
            if (!success)
            {
                string? errorCode = null;
                try { using var json = JsonDocument.Parse(body); if (json.RootElement.TryGetProperty("errorCode", out var code)) errorCode = code.GetString(); }
                catch (JsonException) { }
                output.WriteLine($"{label}: sample={index}, HTTP={(int)response.StatusCode}, error={errorCode ?? "unavailable"}, metrics={count >= 0}");
            }
            return new(elapsed, timings.GetValueOrDefault("app"), timings.GetValueOrDefault("db"), timings.GetValueOrDefault("db-open"), count, success);
        }

        try
        {
            var first = await SendAsync(0);
            var samples = new Sample[Samples];
            for (var offset = 0; offset < Samples; offset += concurrency)
            {
                var group = await Task.WhenAll(Enumerable.Range(offset + 1, Math.Min(concurrency, Samples - offset)).Select(SendAsync));
                group.CopyTo(samples, offset);
            }
            double P(Func<Sample, double> metric, double percentile)
            {
                var ordered = samples.Select(metric).Order().ToArray();
                return ordered[(int)Math.Ceiling(percentile * ordered.Length) - 1];
            }
            var errors = samples.Count(s => !s.Success) + (first.Success ? 0 : 1);
            var p95 = P(s => s.Elapsed, .95);
            output.WriteLine($"{label}: first={first.Elapsed:F1}ms first-db={first.Db:F1}ms first-queries={first.Queries}; " +
                $"n={Samples} concurrency={concurrency} errors={errors}; p50={P(s => s.Elapsed, .5):F1}ms p95={p95:F1}ms " +
                $"p99={P(s => s.Elapsed, .99):F1}ms app-p95={P(s => s.App, .95):F1}ms db-p95={P(s => s.Db, .95):F1}ms " +
                $"db-open-p95={P(s => s.DbOpen, .95):F1}ms queries-p95={P(s => s.Queries, .95):F0}");
            if (errors > 0 || (Environment.GetEnvironmentVariable("CHARGE_PERF_BASELINE") != "1" && p95 >= 1000))
                failures.Add($"{label}: errors={errors}, p95={p95:F1}ms");
        }
        catch (Exception ex)
        {
            // Continue independent scenarios so a single failed command cannot hide the remaining endpoints.
            failures.Add($"{label}: {ex.GetType().Name}");
            output.WriteLine($"{label}: scenario failed ({ex.GetType().Name})");
        }
    }
}
