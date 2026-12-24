using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.Emailing;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Settings;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

public sealed class SmtpStartupPostgresFactAttribute : FactAttribute
{
	public SmtpStartupPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SMTP_STARTUP_TEST_POSTGRES")))
			Skip = "Set SMTP_STARTUP_TEST_POSTGRES to an empty disposable loopback smtp_startup_tests_* database.";
	}
}

[Collection(ApiTestCollection.Name)]
public class SmtpStartupConcurrency_Tests
{
	[SmtpStartupPostgresFact]
	public async Task Shared_database_startup_serializes_creates_repairs_and_rotates_the_global_password()
	{
		var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("SMTP_STARTUP_TEST_POSTGRES"));
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			connection.Database?.StartsWith("smtp_startup_tests_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("SMTP startup tests require a disposable loopback smtp_startup_tests_* database.");
		await using (var database = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql(connection.ConnectionString).Options))
			await database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();

		const string initialPassword = "synthetic-only-smtp-startup";
		const string rotatedPassword = "synthetic-only-smtp-rotation";
		var probe = new SmtpStartupWriteProbe();
		using var first = new SmtpStartupFactory(connection.ConnectionString, initialPassword, probe);
		using var second = new SmtpStartupFactory(connection.ConnectionString, initialPassword, probe);
		var firstStartup = Task.Run(() => first.Services);
		Task<IServiceProvider>? secondStartup = null;
		try
		{
			await probe.FirstInsert.WaitAsync(TimeSpan.FromSeconds(90));
			secondStartup = Task.Run(() => second.Services);
			await probe.Contending.WaitAsync(TimeSpan.FromSeconds(90));
		}
		finally
		{
			probe.Release();
			await firstStartup.WaitAsync(TimeSpan.FromSeconds(120));
			if (secondStartup is not null) await secondStartup.WaitAsync(TimeSpan.FromSeconds(120));
		}

		first.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.IsCancellationRequested.ShouldBeTrue();
		second.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.IsCancellationRequested.ShouldBeTrue();
		(await CountPasswordsAsync(connection.ConnectionString)).ShouldBe(1L);
		await AddDuplicateAsync(connection.ConnectionString);
		(await CountPasswordsAsync(connection.ConnectionString)).ShouldBe(2L);
		using var third = new SmtpStartupFactory(connection.ConnectionString, rotatedPassword, new SmtpStartupWriteProbe(pauseFirst: false));
		third.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.IsCancellationRequested.ShouldBeTrue();
		using var scope = third.Services.CreateScope();
		var settings = scope.ServiceProvider.GetRequiredService<ISettingProvider>();
		(string.Equals(await settings.GetOrNullAsync(EmailSettingNames.Smtp.Password), rotatedPassword,
			StringComparison.Ordinal)).ShouldBeTrue();
		(await CountPasswordsAsync(connection.ConnectionString)).ShouldBe(1L);

		using var fourth = new SmtpStartupFactory(connection.ConnectionString, "", new SmtpStartupWriteProbe(pauseFirst: false));
		fourth.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.IsCancellationRequested.ShouldBeTrue();
		using var fourthScope = fourth.Services.CreateScope();
		(string.Equals(await fourthScope.ServiceProvider.GetRequiredService<ISettingProvider>()
			.GetOrNullAsync(EmailSettingNames.Smtp.Password), rotatedPassword, StringComparison.Ordinal)).ShouldBeTrue();
		(await CountPasswordsAsync(connection.ConnectionString)).ShouldBe(1L);

		var definition = await scope.ServiceProvider.GetRequiredService<ISettingDefinitionManager>().GetAsync(EmailSettingNames.Smtp.Password);
		var encryptedConflict = scope.ServiceProvider.GetRequiredService<ISettingEncryptionService>()
			.Encrypt(definition, "synthetic-only-conflicting-password");
		await AddDuplicateAsync(connection.ConnectionString, encryptedConflict);
		using var conflicting = new SmtpStartupFactory(connection.ConnectionString, rotatedPassword, new SmtpStartupWriteProbe(pauseFirst: false));
		conflicting.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.IsCancellationRequested.ShouldBeFalse();
		(await CountPasswordsAsync(connection.ConnectionString)).ShouldBe(2L);
		(await CountPasswordsAsync(connection.ConnectionString, distinct: true)).ShouldBe(2L);
	}

	private static async Task AddDuplicateAsync(string connectionString, string? encryptedValue = null)
	{
		await using var database = new NpgsqlConnection(connectionString);
		await database.OpenAsync();
		await using var command = new NpgsqlCommand("""
			INSERT INTO "AbpSettings" ("Id", "Name", "Value", "ProviderName", "ProviderKey")
			SELECT @id, "Name", COALESCE(@value, "Value"), "ProviderName", "ProviderKey"
			FROM "AbpSettings" WHERE "Name" = @name AND "ProviderName" = 'G' AND "ProviderKey" IS NULL
			""", database);
		command.Parameters.AddWithValue("id", Guid.NewGuid());
		command.Parameters.AddWithValue("name", EmailSettingNames.Smtp.Password);
		command.Parameters.AddWithValue("value", NpgsqlTypes.NpgsqlDbType.Text, (object?)encryptedValue ?? DBNull.Value);
		(await command.ExecuteNonQueryAsync()).ShouldBe(1);
	}

	private static async Task<long> CountPasswordsAsync(string connectionString, bool distinct = false)
	{
		await using var database = new NpgsqlConnection(connectionString);
		await database.OpenAsync();
		var aggregate = distinct ? "count(distinct \"Value\")" : "count(*)";
		await using var command = new NpgsqlCommand($"""
			SELECT {aggregate} FROM "AbpSettings"
			WHERE "Name" = @name AND "ProviderName" = 'G' AND "ProviderKey" IS NULL
			""", database);
		command.Parameters.AddWithValue("name", EmailSettingNames.Smtp.Password);
		return (long)(await command.ExecuteScalarAsync())!;
	}

	private sealed class SmtpStartupFactory(string connection, string password, SmtpStartupWriteProbe probe)
		: ShikshaMitraApiTestFactory
	{
		protected override bool InitializeTestData => false;

		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
			{
				["ConnectionStrings:Default"] = connection,
				["Settings:SmtpPassword"] = password,
				["BackgroundWorkers:IsEnabled"] = "true"
			}));
		}

		protected override void ConfigureTestDatabase(IServiceCollection services) =>
			services.Configure<AbpDbContextOptions>(options => options.Configure(context =>
				context.DbContextOptions.UseNpgsql(connection).AddInterceptors(probe)));
	}

	private sealed class SmtpStartupWriteProbe(bool pauseFirst = true) : DbCommandInterceptor
	{
		private readonly TaskCompletionSource firstInsert = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly TaskCompletionSource contending = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private int inserts;

		public Task FirstInsert => firstInsert.Task;
		public Task Contending => contending.Task;
		public void Release() => released.TrySetResult();

		public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
			CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
		{
			await ObserveAsync(command, cancellationToken);
			return result;
		}

		public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
			CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
		{
			await ObserveAsync(command, cancellationToken);
			return result;
		}

		private async Task ObserveAsync(DbCommand command, CancellationToken cancellationToken)
		{
			if (!pauseFirst) return;
			if (firstInsert.Task.IsCompleted && command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal))
				contending.TrySetResult();
			if (!command.CommandText.Contains("INSERT INTO \"AbpSettings\"", StringComparison.Ordinal)) return;
			if (Interlocked.Increment(ref inserts) == 1)
			{
				firstInsert.TrySetResult();
				await released.Task.WaitAsync(TimeSpan.FromSeconds(90), cancellationToken);
			}
			else contending.TrySetResult();
		}
	}
}
