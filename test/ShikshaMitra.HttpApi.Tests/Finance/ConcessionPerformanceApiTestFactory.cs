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
using ShikshaMitra.EntityFrameworkCore.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.Receipts;
using Volo.Abp.Auditing;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Finance.ConcessionRequests;

public sealed class ConcessionPerformanceFactAttribute : FactAttribute
{
	public ConcessionPerformanceFactAttribute()
	{
		if (Environment.GetEnvironmentVariable("CONCESSION_PERF") != "1" ||
			string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CONCESSION_PERF_TEST_POSTGRES")))
			Skip = "Set CONCESSION_PERF=1 and supply an empty loopback concession_perf_* PostgreSQL database.";
	}
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ConcessionPerformanceCollection
{
	public const string Name = "Concession PostgreSQL performance";
}

public sealed class ConcessionPerformanceApiTestFactory : FinanceReceiptApiTestFactory
{
	private readonly string connectionString = ReadConnectionString();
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
				["ConnectionStrings:Default"] = connectionString,
				["PerformanceDiagnostics:IncludeRequestPhases"] = "true",
			}));
		builder.ConfigureTestServices(services =>
		{
			services.Configure<MvcOptions>(options => options.Filters.Add(new QueryCountFilter()));
			services.Configure<AbpAuditingOptions>(options => options.IsEnabled = true);
			services.AddTransient<IReceiptNumberSequenceRepository, EfCoreReceiptNumberSequenceRepository>();
		});
	}

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		// Require a fresh database; never clear or modify an existing school schema.
		using (var connection = new NpgsqlConnection(connectionString))
		{
			connection.Open();
			using var guard = new NpgsqlCommand(
				"SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema'))", connection);
			if (guard.ExecuteScalar() is true)
				throw new InvalidOperationException("The concession benchmark requires an empty, disposable database.");
		}
		services.Configure<AbpDbContextOptions>(options =>
			options.Configure(context => UseTestPostgres(context, connectionString)));
		using var database = new ShikshaMitraDbContext(
			new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(connectionString).Options);
		database.GetService<IRelationalDatabaseCreator>().CreateTables();
	}

	private static string ReadConnectionString()
	{
		var value = Environment.GetEnvironmentVariable("CONCESSION_PERF_TEST_POSTGRES");
		if (string.IsNullOrWhiteSpace(value))
			throw new InvalidOperationException("A disposable concession benchmark database is required.");
		var connection = new NpgsqlConnectionStringBuilder(value);
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			connection.Database?.StartsWith("concession_perf_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Use a loopback PostgreSQL database named concession_perf_*.");
		return connection.ConnectionString;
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
