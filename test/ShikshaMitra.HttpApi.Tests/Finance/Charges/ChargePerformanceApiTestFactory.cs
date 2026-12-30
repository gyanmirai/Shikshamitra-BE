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
using Microsoft.Extensions.Hosting;
using Npgsql;
using ShikshaMitra.Diagnostics;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.Auditing;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Finance.Charges;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ChargePerformanceCollection
{
	public const string Name = "Charges PostgreSQL performance";
}

public sealed class ChargePerformanceApiTestFactory : FinanceReceiptApiTestFactory
{
	private readonly Lazy<string> connection = new(ReadConnectionString);
	private string ConnectionString => connection.Value;
	protected override bool SeedTransactionally => true;
	internal double HostStartupMilliseconds { get; private set; }

	internal async Task AnalyzeSeededDatabaseAsync()
	{
		await using var databaseConnection = new NpgsqlConnection(ConnectionString);
		await databaseConnection.OpenAsync();
		await using var command = new NpgsqlCommand("ANALYZE", databaseConnection) { CommandTimeout = 120 };
		await command.ExecuteNonQueryAsync();
	}

	protected override IHost CreateHost(IHostBuilder builder)
	{
		var started = Stopwatch.GetTimestamp();
		var host = base.CreateHost(builder);
		HostStartupMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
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
			services.Configure<AbpAuditingOptions>(options => options.IsEnabled = true);
		});
	}

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		using (var databaseConnection = new NpgsqlConnection(ConnectionString))
		{
			databaseConnection.Open();
			using var guard = new NpgsqlCommand(
				"SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema'))",
				databaseConnection);
			if (guard.ExecuteScalar() is true)
				throw new InvalidOperationException("Charge benchmarks require an empty, disposable PostgreSQL database.");
		}
		services.Configure<AbpDbContextOptions>(options =>
			options.Configure(context => UseTestPostgres(context, ConnectionString)));
		using var database = new ShikshaMitraDbContext(
			new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(ConnectionString).Options);
		database.GetService<IRelationalDatabaseCreator>().CreateTables();
	}

	private static string ReadConnectionString()
	{
		var raw = Environment.GetEnvironmentVariable("CHARGE_PERF_TEST_POSTGRES");
		if (string.IsNullOrWhiteSpace(raw))
			throw new InvalidOperationException("A disposable charge benchmark PostgreSQL database is required.");
		var value = new NpgsqlConnectionStringBuilder(raw);
		if (value.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			value.Database?.StartsWith("charges_perf_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Use a loopback PostgreSQL database named charges_perf_*.");
		return value.ConnectionString;
	}

	private sealed class QueryCountFilter : IAsyncActionFilter
	{
		public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
		{
			if (ApiRequestTimingScope.Current is { } timing)
				context.HttpContext.Response.OnStarting(() =>
				{
					context.HttpContext.Response.Headers["X-Test-Db-Command-Count"] =
						timing.CommandCount.ToString(CultureInfo.InvariantCulture);
					return Task.CompletedTask;
				});
			await next();
		}
	}
}
