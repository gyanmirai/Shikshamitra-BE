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

namespace ShikshaMitra.Finance.Fees.Settings;

public sealed class FeeSettingsPerformanceFactAttribute : FactAttribute
{
	public FeeSettingsPerformanceFactAttribute()
	{
		if (Environment.GetEnvironmentVariable("FEE_SETTINGS_PERF") != "1" ||
			string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FEE_SETTINGS_PERF_TEST_POSTGRES")))
			Skip = "Set FEE_SETTINGS_PERF=1 and supply a disposable loopback fee_settings_perf_* PostgreSQL database.";
		else if (Environment.GetEnvironmentVariable("FEE_SETTINGS_PERF_CATEGORY_ONLY") == "1")
			Skip = "The focused fee-category benchmark is selected.";
		else if (Environment.GetEnvironmentVariable("FEE_SETTINGS_PERF_INITIAL_PAGES") == "1")
			Skip = "The focused initial settings pages benchmark is selected.";
	}
}

public sealed class FeeSettingsInitialPagesPerformanceFactAttribute : FactAttribute
{
	public FeeSettingsInitialPagesPerformanceFactAttribute()
	{
		if (Environment.GetEnvironmentVariable("FEE_SETTINGS_PERF") != "1" ||
			Environment.GetEnvironmentVariable("FEE_SETTINGS_PERF_INITIAL_PAGES") != "1" ||
			string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FEE_SETTINGS_PERF_TEST_POSTGRES")))
			Skip = "Set FEE_SETTINGS_PERF=1, FEE_SETTINGS_PERF_INITIAL_PAGES=1 and supply a disposable PostgreSQL database.";
	}
}

public sealed class FeeSettingsCategoryPerformanceFactAttribute : FactAttribute
{
	public FeeSettingsCategoryPerformanceFactAttribute()
	{
		if (Environment.GetEnvironmentVariable("FEE_SETTINGS_PERF") != "1" ||
			Environment.GetEnvironmentVariable("FEE_SETTINGS_PERF_CATEGORY_ONLY") != "1" ||
			string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FEE_SETTINGS_PERF_TEST_POSTGRES")))
			Skip = "Set FEE_SETTINGS_PERF=1, FEE_SETTINGS_PERF_CATEGORY_ONLY=1 and supply a disposable PostgreSQL database.";
	}
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class FeeSettingsPerformanceCollection
{
	public const string Name = "Fee settings PostgreSQL performance";
}

public sealed class FeeSettingsPerformanceApiTestFactory : FinanceReceiptApiTestFactory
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
				throw new InvalidOperationException("Fee settings performance requires an empty, disposable PostgreSQL database.");
		}
		services.Configure<AbpDbContextOptions>(options =>
			options.Configure(context => UseTestPostgres(context, ConnectionString)));
		using var database = new ShikshaMitraDbContext(
			new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(ConnectionString).Options);
		database.GetService<IRelationalDatabaseCreator>().CreateTables();
	}

	private static string ReadConnectionString()
	{
		var raw = Environment.GetEnvironmentVariable("FEE_SETTINGS_PERF_TEST_POSTGRES");
		if (string.IsNullOrWhiteSpace(raw))
			throw new InvalidOperationException("A disposable fee settings benchmark PostgreSQL database is required.");
		var connection = new NpgsqlConnectionStringBuilder(raw);
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			connection.Database?.StartsWith("fee_settings_perf_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Use a loopback PostgreSQL database named fee_settings_perf_*.");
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
