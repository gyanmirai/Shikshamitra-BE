using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;
using Npgsql;
using ShikshaMitra.Diagnostics;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.Auditing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Timing;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Finance.Policies;

public sealed class CollectionPolicyPerformanceFactAttribute : FactAttribute
{
	public CollectionPolicyPerformanceFactAttribute()
	{
		if (Environment.GetEnvironmentVariable("COLLECTION_POLICY_PERF") != "1" ||
			string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("COLLECTION_POLICY_PERF_TEST_POSTGRES")))
			Skip = "Set COLLECTION_POLICY_PERF=1 and supply a disposable loopback collection_policy_perf_* PostgreSQL database.";
	}
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CollectionPolicyPerformanceCollection
{
	public const string Name = "Collection policy PostgreSQL performance";
}

public sealed class CollectionPolicyPerformanceApiTestFactory : FinanceReceiptApiTestFactory
{
	private readonly Lazy<string> connection = new(ReadConnectionString);
	private string ConnectionString => connection.Value;
	protected override bool SeedTransactionally => true;
	internal double ColdHostMilliseconds { get; private set; }

	protected override IHost CreateHost(IHostBuilder builder)
	{
		var started = Stopwatch.GetTimestamp();
		var host = base.CreateHost(builder);
		ColdHostMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
		return host;
	}

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
			new Dictionary<string, string?>
			{
				["ConnectionStrings:Default"] = ConnectionString,
				["PerformanceDiagnostics:IncludeRequestPhases"] = "true"
			}));
		builder.ConfigureTestServices(services =>
		{
			services.Configure<MvcOptions>(options => options.Filters.Add(new QueryCountFilter()));
			services.Replace(ServiceDescriptor.Transient<IClock, BenchmarkClock>());
			// Use the normal audit path for the PostgreSQL benchmark, including writes.
			services.Configure<AbpAuditingOptions>(options => options.IsEnabled = true);
		});
	}

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		// The test never creates, resets or drops a database. Refuse any existing user table,
		// even if the supplied database has the expected disposable name.
		using (var connection = new NpgsqlConnection(ConnectionString))
		{
			connection.Open();
			using var guard = new NpgsqlCommand(
				"SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema'))",
				connection);
			if (guard.ExecuteScalar() is true)
				throw new InvalidOperationException("Collection policy performance requires an empty, disposable PostgreSQL database.");
		}
		services.Configure<AbpDbContextOptions>(options =>
			options.Configure(context => UseTestPostgres(context, ConnectionString)));
		using var database = new ShikshaMitraDbContext(
			new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(ConnectionString).Options);
		database.GetService<IRelationalDatabaseCreator>().CreateTables();
	}

	private static string ReadConnectionString()
	{
		var raw = Environment.GetEnvironmentVariable("COLLECTION_POLICY_PERF_TEST_POSTGRES");
		if (string.IsNullOrWhiteSpace(raw))
			throw new InvalidOperationException("A disposable collection policy benchmark PostgreSQL database is required.");
		var connection = new NpgsqlConnectionStringBuilder(raw);
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			connection.Database?.StartsWith("collection_policy_perf_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Use a loopback PostgreSQL database named collection_policy_perf_*.");
		return connection.ConnectionString;
	}

	// Keep publication inside the shared fixture's June 2025-May 2026 board period
	// so benchmark results remain valid as the real calendar advances.
	[DisableConventionalRegistration]
	private sealed class BenchmarkClock(IOptions<AbpClockOptions> options, ICurrentTimezoneProvider currentTimezone,
		ITimezoneProvider timezones) : Clock(options, currentTimezone, timezones)
	{
		public override DateTime Now => new(2025, 11, 15, 12, 0, 0, DateTimeKind.Utc);
	}

	// Test-only response instrumentation. The production middleware already records
	// request-local timings and command counts; no SQL text or parameters are exposed.
	private sealed class QueryCountFilter : IAsyncActionFilter
	{
		public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
		{
			if (ApiRequestTimingScope.Current is { } timing)
			{
				context.HttpContext.Response.OnStarting(() =>
				{
					context.HttpContext.Response.Headers["X-Test-Db-Command-Count"] =
						timing.CommandCount.ToString(CultureInfo.InvariantCulture);
					return Task.CompletedTask;
				});
			}
			await next();
		}
	}
}
