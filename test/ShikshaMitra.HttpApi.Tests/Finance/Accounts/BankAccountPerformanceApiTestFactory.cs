using System;
using System.Collections.Generic;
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
using Npgsql;
using ShikshaMitra.Diagnostics;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.Auditing;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Finance.Accounts;

public sealed class BankAccountPerformanceFactAttribute : FactAttribute
{
	public BankAccountPerformanceFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BANK_ACCOUNT_PERF_POSTGRES")))
			Skip = "Supply an empty, disposable loopback bank_perf_* database.";
	}
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class BankAccountPerformanceCollection
{
	public const string Name = "Bank account PostgreSQL performance";
}

public sealed class BankAccountPerformanceApiTestFactory : FinanceReceiptApiTestFactory
{
	private readonly Lazy<string> connection = new(ReadConnection);
	protected override bool SeedTransactionally => true;

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
			new Dictionary<string, string?>
			{
				["ConnectionStrings:Default"] = connection.Value,
				["PerformanceDiagnostics:IncludeRequestPhases"] = "true"
			}));
		builder.ConfigureTestServices(services =>
		{
			services.Configure<AbpAuditingOptions>(options => options.IsEnabled = true);
			services.Configure<MvcOptions>(options => options.Filters.Add(new QueryCountFilter()));
		});
	}

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		using (var db = new NpgsqlConnection(connection.Value))
		{
			db.Open();
			using var guard = new NpgsqlCommand(
				"SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema'))", db);
			if (guard.ExecuteScalar() is true)
				throw new InvalidOperationException("Bank account performance requires an empty disposable database.");
		}
		services.Configure<AbpDbContextOptions>(options => options.Configure(context => UseTestPostgres(context, connection.Value)));
		using var database = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql(connection.Value).Options);
		database.GetService<IRelationalDatabaseCreator>().CreateTables();
	}

	private static string ReadConnection()
	{
		var result = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("BANK_ACCOUNT_PERF_POSTGRES"));
		if (result.Host is not ("localhost" or "127.0.0.1" or "::1") ||
			result.Database?.StartsWith("bank_perf_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Use an empty disposable loopback bank_perf_* database.");
		return result.ConnectionString;
	}

	private sealed class QueryCountFilter : IAsyncActionFilter
	{
		public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
		{
			if (ApiRequestTimingScope.Current is { } timing)
				context.HttpContext.Response.OnStarting(() =>
				{
					context.HttpContext.Response.Headers["X-Test-Db-Command-Count"] = timing.CommandCount.ToString(CultureInfo.InvariantCulture);
					return Task.CompletedTask;
				});
			await next();
		}
	}
}
