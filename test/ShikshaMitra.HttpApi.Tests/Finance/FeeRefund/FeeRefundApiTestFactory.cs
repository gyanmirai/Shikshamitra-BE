using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.TestHost;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Seeders;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.EntityFrameworkCore.Finance.Fees.Receipts;
using ShikshaMitra.Students.Records;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Finance.FeeRefunds;

[CollectionDefinition(Name)]
public sealed class FeeRefundApiTestCollection : ICollectionFixture<FeeRefundApiTestFactory>
{
    public const string Name = "Fee Refund API";
}

public sealed class FeeRefundPostgresFactAttribute : FactAttribute
{
    public FeeRefundPostgresFactAttribute() => Skip = FeeRefundTestDatabase.SkipReason;
}

public sealed class FeeRefundPostgresTheoryAttribute : TheoryAttribute
{
    public FeeRefundPostgresTheoryAttribute() => Skip = FeeRefundTestDatabase.SkipReason;
}

/// <summary>The migrated, disposable loopback database shared by the refund workflow fixtures.</summary>
internal static class FeeRefundTestDatabase
{
    private const string ConnectionVariable = "SHIKSHAMITRA_REFUND_TEST_DB";
    private const string Requirement =
        $"Set {ConnectionVariable} to a migrated, disposable loopback refund_workflow_test_* PostgreSQL database.";

    public static string? SkipReason =>
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)) ? Requirement : null;

    public static string ConnectionString
    {
        get
        {
            var connection = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable));
            if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
                connection.Database?.StartsWith("refund_workflow_test_", StringComparison.OrdinalIgnoreCase) != true)
                throw new InvalidOperationException(Requirement);
            return connection.ConnectionString;
        }
    }
}

public sealed class RefundSchemaFactAttribute : FactAttribute
{
    public RefundSchemaFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SHIKSHAMITRA_REFUND_MIGRATE_EMPTY") != "1")
            Skip = "Requires an empty local refund security database and a separate test process.";
    }
}

public sealed class FeeRefundSchema_Tests
{
    [RefundSchemaFact]
    public async System.Threading.Tasks.Task Migrations_create_the_refund_schema_from_an_empty_database()
    {
        var connectionString = FeeRefundTestDatabase.ConnectionString;
        var settings = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
        Assert.Equal("127.0.0.1", settings.Host);
        Assert.Equal("refund_workflow_test_security", settings.Database);
        ShikshaMitraEfCoreEntityExtensionMappings.Configure();
        await using var db = new ShikshaMitraDbContext(
            new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(connectionString).Options);
        Assert.False(await db.Database.SqlQueryRaw<bool>(
            "SELECT EXISTS (SELECT FROM pg_catalog.pg_tables WHERE schemaname NOT IN ('pg_catalog','information_schema')) AS \"Value\"").SingleAsync());
        await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }
}

public sealed class FeeRefundApiTestFactory : ShikshaMitraApiTestFactory
{
    // Each workflow test chooses its own reviewer and reporting line, so skip the shared HR fixtures.
    protected override bool IncludeHrFixtures => false;

    public StudentRecordsInsertBarrier Barrier { get; } = new();
    public ConcurrentQueue<string> ServerErrors { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration(configuration =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ShikshaMitraSeederProfile.ContextPropertyName] = ShikshaMitraSeederProfile.Minimal,
                ["ConnectionStrings:Default"] = FeeRefundTestDatabase.ConnectionString
            }));
        builder.ConfigureTestServices(services =>
        {
            // Host uses Serilog without provider forwarding. Capture only test exception diagnostics.
            services.Replace(ServiceDescriptor.Singleton<ILoggerFactory>(_ =>
                LoggerFactory.Create(logging => logging.AddProvider(new RefundExceptionLoggerProvider(ServerErrors)))));
            services.AddTransient<IReceiptNumberSequenceRepository, EfCoreReceiptNumberSequenceRepository>();
        });
    }

    protected override void ConfigureTestDatabase(IServiceCollection services)
    {
        var connectionString = FeeRefundTestDatabase.ConnectionString;
        services.Configure<AbpDbContextOptions>(options =>
			options.Configure(context => UseTestPostgres(context, connectionString)
                .AddInterceptors(Barrier, new StudentRecordsTransactionFailureObserver(Barrier))));
    }

    private sealed class RefundExceptionLoggerProvider(ConcurrentQueue<string> errors) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new RefundExceptionLogger(errors, categoryName);
        public void Dispose() { }

        private sealed class RefundExceptionLogger(ConcurrentQueue<string> errors, string categoryName) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (exception != null && IsEnabled(logLevel)) errors.Enqueue($"{categoryName}\n{exception}");
            }
        }
    }
}
