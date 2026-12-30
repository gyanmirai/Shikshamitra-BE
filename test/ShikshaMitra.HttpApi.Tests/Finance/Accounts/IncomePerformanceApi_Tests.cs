using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Accounts.Transactions.Dtos;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Finance.Accounts;

public sealed class IncomePerformanceFactAttribute : FactAttribute
{
    public IncomePerformanceFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("INCOME_PERF_TEST_POSTGRES") is null)
            Skip = "Set INCOME_PERF_TEST_POSTGRES to an empty, disposable loopback income_perf_* database.";
    }
}

public sealed class IncomePerformanceApiTestFactory : FinanceReceiptApiTestFactory
{
    private readonly string connectionString = ReadConnection();
    protected override bool SeedTransactionally => true;

    private static string ReadConnection()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("INCOME_PERF_TEST_POSTGRES"));
        if (connection.Host is not ("localhost" or "127.0.0.1" or "::1") ||
            connection.Database?.StartsWith("income_perf_", StringComparison.Ordinal) != true)
            throw new InvalidOperationException("Income benchmarks require a disposable loopback income_perf_* database.");
        return connection.ConnectionString;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = connectionString,
                ["PerformanceDiagnostics:IncludeRequestPhases"] = "true"
            }));
    }

    protected override void ConfigureTestDatabase(IServiceCollection services)
    {
        services.Configure<AbpDbContextOptions>(options =>
            options.Configure(context => UseTestPostgres(context, connectionString)));
        using var database = new ShikshaMitraDbContext(
            new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(connectionString).Options);
        // CreateTables refuses an existing schema rather than clearing any data.
        database.GetService<IRelationalDatabaseCreator>().CreateTables();
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class IncomePerformanceCollection
{
    public const string Name = "Income performance";
}

[Collection(IncomePerformanceCollection.Name)]
public sealed class IncomePerformanceApi_Tests(IncomePerformanceApiTestFactory factory, ITestOutputHelper output)
    : ShikshaMitraApiTestBase(factory), IClassFixture<IncomePerformanceApiTestFactory>
{
    private const int Samples = 20;
    private const int RowsPerCategory = 500;
    private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);

    [IncomePerformanceFact]
    public async Task All_income_routes_on_postgres()
    {
        await EnsureDefaultTestUserHasTenantWideScopeAsync();
        await CashTestDates.EnsureCurrentYearAsync(Client, Factory.SeededAcademicYearId, JsonOptions);
        var date = await CashTestDates.InYearAsync(Factory.Services, Factory.SeededAcademicYearId);
        var (category, bank, rows) = await SeedAsync(date);
        var list = $"/api/incomes?academicYearId={Factory.SeededAcademicYearId}";
        var results = new Dictionary<string, double>();
        output.WriteLine($"PostgreSQL TestServer, synthetic authentication, {RowsPerCategory * 4} confirmed incomes, four categories, {Samples} measured requests per scenario.");

        async Task Measure(string name, Func<int, Task<HttpResponseMessage>> request,
            HttpStatusCode status, int concurrency = 1) =>
            results.Add(name, await MeasureAsync(name, request, status, concurrency));

        await Measure("GET list", i => Client.GetAsync(list + $"&page={1 + i % 4}&pageSize=25"), HttpStatusCode.OK, 4);
        await Measure("GET search", i => Client.GetAsync(list + $"&search=IncomePerf&page={1 + i % 4}&pageSize=100"), HttpStatusCode.OK, 4);
        await Measure("GET detail", i => Client.GetAsync($"/api/incomes/{rows[i]}"), HttpStatusCode.OK, 4);

        var register = $"/api/accounts/register?academicYearId={Factory.SeededAcademicYearId}&direction=income";
        await Measure("GET income register", i => Client.GetAsync(register + $"&page={1 + i % 4}&pageSize=25"), HttpStatusCode.OK, 4);
        await Measure("GET income register detail", i => Client.GetAsync($"/api/accounts/register/income/{rows[i]}?academicYearId={Factory.SeededAcademicYearId}"), HttpStatusCode.OK, 4);
        await Measure("GET income routing options", _ => Client.GetAsync($"/api/finance-routing-options?academicYearId={Factory.SeededAcademicYearId}&operation=income-entry"), HttpStatusCode.OK, 4);

        var page = await GetAndReadAsync<TransactionListResponse>(list + "&search=IncomePerf&pageSize=100");
        page.TotalCount.ShouldBe(RowsPerCategory * 4);
        page.Items.Count.ShouldBe(100);
        page.Items.ShouldAllBe(item => item.CategoryTags.Contains("Synthetic") && item.Amount == 100m);
        var detail = await GetAndReadAsync<TransactionDetailsResponse>($"/api/incomes/{rows[0]}");
        detail.TransactionList.Count.ShouldBe(RowsPerCategory);
        detail.TransactionInformation.TotalAmountReceived.ShouldBe(RowsPerCategory * 100m);

        var writeIds = Enumerable.Range(0, Samples + 1).Select(_ => Guid.NewGuid()).ToArray();
        TransactionCreateRequest BankCreate(int i) => new()
        {
            IdempotencyKey = writeIds[i], Name = $"IncomePerf write {i}", CategoryId = category,
            BankAccountId = bank, CategoryTags = ["Synthetic"], Amount = 100, PaymentDate = date,
            PaymentMethod = 3
        };
        await Measure("POST bank income", i => Client.PostAsJsonAsync(list, BankCreate(i), JsonOptions), HttpStatusCode.Created);
        await Measure("POST cash income", i => Client.PostAsJsonAsync(list, new TransactionCreateRequest
        {
            IdempotencyKey = Guid.NewGuid(), Name = $"IncomePerf cash {i}", CategoryId = category,
            CategoryTags = ["Synthetic"], Amount = 50, PaymentDate = date, PaymentMethod = 0
        }, JsonOptions), HttpStatusCode.Created);
        await Measure("POST replay", i => Client.PostAsJsonAsync(list, BankCreate(i), JsonOptions), HttpStatusCode.Created);
        await Measure("PUT update", i => Client.PutAsJsonAsync($"/api/incomes/{writeIds[i]}", new TransactionUpdateRequest
        {
            CategoryId = category, Name = $"IncomePerf updated {i}", CategoryTags = ["Synthetic"],
            Amount = 120, PaymentDate = date.UtcDateTime, PaymentMethod = 3
        }, JsonOptions), HttpStatusCode.OK);
        await Measure("DELETE", i => Client.DeleteAsync($"/api/incomes/{writeIds[i]}"), HttpStatusCode.OK);

        (await Client.GetAsync($"/api/incomes/{writeIds[0]}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var anonymous = CreateAnonymousClient();
        (await anonymous.GetAsync(list)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        using var restricted = Factory.CreateClient();
        restricted.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "accountant");
        restricted.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
            ShikshaMitraSubmodulePermissions.Finance.Accounts_ExpenseTracking.View);
        (await restricted.GetAsync(list)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await restricted.GetAsync($"/api/incomes/{rows[0]}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await restricted.PostAsJsonAsync(list, BankCreate(0), JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await restricted.PutAsJsonAsync($"/api/incomes/{rows[0]}", new TransactionUpdateRequest
        {
            CategoryId = category, Name = "Denied", Amount = 100, PaymentMethod = 3, PaymentDate = date.UtcDateTime
        }, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await restricted.DeleteAsync($"/api/incomes/{rows[0]}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        if (Environment.GetEnvironmentVariable("INCOME_PERF_BASELINE") != "1")
            foreach (var (name, p95) in results)
                p95.ShouldBeLessThan(1000, name);
    }

    private async Task<(Guid Category, Guid Bank, Guid[] Rows)> SeedAsync(DateTimeOffset date)
    {
        using var serviceScope = Factory.Services.CreateScope();
        var services = serviceScope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
        using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        var year = Factory.SeededAcademicYearId;
        var bankId = Guid.NewGuid();
        await services.GetRequiredService<IRepository<BankAccount, Guid>>().InsertAsync(new BankAccount(
            bankId, year, "Income benchmark bank", "Synthetic branch", null, "School",
            Enum.GetValues<BankAccountType>().First(), "123456789012", null, "TEST0001234", null, tenantId: TenantId));

        var categoryIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        var rows = new List<Transaction>();
        for (var categoryIndex = 0; categoryIndex < categoryIds.Length; categoryIndex++)
        {
            var categoryId = categoryIds[categoryIndex];
            var categoryName = $"IncomePerf Category {categoryIndex}";
            await services.GetRequiredService<IRepository<TransactionCategory, Guid>>().InsertAsync(
                new TransactionCategory(categoryId, TenantId, year, TransactionType.Income, categoryName,
                    null, ["Synthetic"], code: categoryId.ToString("N")));
            for (var index = 0; index < RowsPerCategory; index++)
            {
                var row = new Transaction(Guid.NewGuid(), TenantId, year, categoryId,
                    $"IncomePerf {categoryIndex}-{index}", ["Synthetic"], 100, 3, date.UtcDateTime,
                    "Synthetic income", TransactionType.Income);
                row.SetManualRouting(categoryName, bankId, "Income benchmark bank • 9012", null);
                rows.Add(row);
            }
        }
        await services.GetRequiredService<IRepository<Transaction, Guid>>().InsertManyAsync(rows);
        await uow.CompleteAsync();
        return (categoryIds[0], bankId, rows.Take(RowsPerCategory).Select(row => row.Id).ToArray());
    }

    private sealed record Sample(double Elapsed, double Db);

    private async Task<double> MeasureAsync(string name, Func<int, Task<HttpResponseMessage>> request,
        HttpStatusCode status, int concurrency)
    {
        using var commands = new CommandCounter();
        async Task<Sample> SendAsync(int index)
        {
            var start = Stopwatch.GetTimestamp();
            using var response = await request(index);
            _ = await response.Content.ReadAsByteArrayAsync();
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            response.StatusCode.ShouldBe(status, name);
            response.Headers.TryGetValues("Server-Timing", out var headers).ShouldBeTrue(name);
            var db = headers!.SelectMany(header => header.Split(',')).Select(part => part.Trim())
                .Single(part => part.StartsWith("db;dur=", StringComparison.Ordinal));
            return new Sample(elapsed, double.Parse(db["db;dur=".Length..], CultureInfo.InvariantCulture));
        }

        var first = await SendAsync(0);
        var firstCommands = commands.Count;
        var samples = new List<Sample>(Samples);
        for (var i = 1; i <= Samples; i += concurrency)
            samples.AddRange(await Task.WhenAll(Enumerable.Range(i, Math.Min(concurrency, Samples - i + 1)).Select(SendAsync)));
        double Percentile(Func<Sample, double> selector, double percentile) =>
            samples.Select(selector).Order().ElementAt((int)Math.Ceiling(Samples * percentile) - 1);
        var p95 = Percentile(sample => sample.Elapsed, .95);
        output.WriteLine($"{name}: first={first.Elapsed:F1}ms; first-db={first.Db:F1}ms; first-commands={firstCommands}; " +
            $"n={Samples}; concurrency={concurrency}; errors=0; p50={Percentile(sample => sample.Elapsed, .5):F1}ms; " +
            $"p95={p95:F1}ms; p99={Percentile(sample => sample.Elapsed, .99):F1}ms; " +
            $"db-p95={Percentile(sample => sample.Db, .95):F1}ms; total-commands={commands.Count - firstCommands}; " +
            $"mean-commands={(commands.Count - firstCommands) / (double)Samples:F1}");
        return p95;
    }

    // Count EF commands (including DML and scalar commands) across the isolated scenario.
    private sealed class CommandCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> subscriptions = [];
        private readonly IDisposable all;
        private int count;
        public int Count => Volatile.Read(ref count);
        public CommandCounter() => all = DiagnosticListener.AllListeners.Subscribe(this);
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore")
                subscriptions.Add(listener.Subscribe(this));
        }
        public void OnNext(KeyValuePair<string, object?> item)
        {
            if (item.Key == "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted")
                Interlocked.Increment(ref count);
        }
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void Dispose()
        {
            all.Dispose();
            foreach (var subscription in subscriptions) subscription.Dispose();
        }
    }
}
