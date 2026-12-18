using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.ProfessionalManagement;

public sealed class PerformanceMigrationFactAttribute : FactAttribute
{
	internal const string Variable = "PERFORMANCE_MIGRATION_TEST_POSTGRES";

	public PerformanceMigrationFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
			Skip = "Requires a fresh, disposable loopback teacher_pilot_tests_* database.";
	}
}

public class PerformanceMigration_Tests
{
	[PerformanceMigrationFact]
	public async Task Annual_uniqueness_replaces_present_or_missing_tenant_index()
	{
		var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PerformanceMigrationFactAttribute.Variable));
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			connection.Database?.StartsWith("teacher_pilot_tests_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Only disposable loopback databases are permitted.");

		await using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql(connection.ConnectionString).Options);
		if (await db.GetService<IRelationalDatabaseCreator>().HasTablesAsync())
			throw new InvalidOperationException("The migration fixture must be empty.");

		var migrator = db.GetService<IMigrator>();
		const string previous = "20261217014611_AddFormalStaffAppraisals";
		const string target = "20261217041441_CompletePerformanceManagement";
		await migrator.MigrateAsync(previous);
		foreach (var missingIndex in new[] { false, true })
		{
			if (missingIndex)
				await db.Database.ExecuteSqlRawAsync("""DROP INDEX "IX_AppTeacherPilotCohorts_TenantId";""");
			await migrator.MigrateAsync(target);
			var indexes = await db.Database.SqlQueryRaw<string>("""
				SELECT indexdef AS "Value" FROM pg_indexes
				WHERE schemaname = current_schema() AND tablename = 'AppTeacherPilotCohorts'
				""").ToListAsync();
			indexes.ShouldContain(sql => sql.StartsWith("CREATE UNIQUE INDEX", StringComparison.Ordinal) &&
				sql.EndsWith("(\"TenantId\", \"AcademicYearId\")", StringComparison.Ordinal));
			indexes.ShouldNotContain(sql => sql.EndsWith("(\"TenantId\")", StringComparison.Ordinal));
			if (!missingIndex) await migrator.MigrateAsync(previous);
		}
	}
}
