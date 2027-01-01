using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.EntityFrameworkCore.Tests.Security;

public sealed class AttendancePilotFactAttribute : FactAttribute
{
	public AttendancePilotFactAttribute()
	{
		if (Environment.GetEnvironmentVariable("ATTENDANCE_PILOT_PORT") == null)
			Skip = "Use scripts/testing/protection-recovery.py --rls-only with a disposable cluster.";
	}
}

public sealed class AttendanceRowSecurity_Tests(ITestOutputHelper output)
{
	private static readonly Guid First = Guid.NewGuid();
	private static readonly Guid Second = Guid.NewGuid();

	private static NpgsqlDataSource Pool(string role)
	{
		var settings = new NpgsqlConnectionStringBuilder
		{
			Host = "127.0.0.1", Database = "rls_attendance_pilot",
			Port = int.Parse(Environment.GetEnvironmentVariable("ATTENDANCE_PILOT_PORT")!),
			Username = role, Password = Environment.GetEnvironmentVariable(role.ToUpperInvariant())
				?? throw new InvalidOperationException("Missing synthetic pilot login."),
			MaxPoolSize = 1, Timeout = 10, CommandTimeout = 120
		};
		return NpgsqlDataSource.Create(settings.ConnectionString);
	}

	[AttendancePilotFact]
	public async Task Attendance_isolation_survives_pool_reuse_and_schema_changes()
	{
		StudentTestKeys.Initialize();
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		await using var owner = Pool("pilot_owner");
		await using var app = Pool("pilot_app");
		await using var worker = Pool("pilot_worker");
		await using (var db = new ShikshaMitraDbContext(
			new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(owner).Options))
		{
			Assert.False(await db.Database.SqlQueryRaw<bool>(
				"SELECT EXISTS (SELECT FROM pg_tables WHERE schemaname='public') AS \"Value\"").SingleAsync());
			await db.Database.MigrateAsync();
			Assert.Empty(await db.Database.GetPendingMigrationsAsync());
		}

		await using var create = owner.CreateCommand(
			"""CREATE TABLE pilot_entries (LIKE "AppAttendanceEntries" INCLUDING ALL)""");
		await create.ExecuteNonQueryAsync();
		await using (var seed = owner.CreateCommand("""
			INSERT INTO pilot_entries
			  ("Id","TenantId","StudentId","AttendanceDayId","SchoolDate","Status","CreationTime",
			   "DenominatorCredit","ExcludedFromPercentage","HalfDay","IsDeleted","Late","MarkedByUserId")
			SELECT gen_random_uuid(), school, gen_random_uuid(), gen_random_uuid(), DATE '2026-01-01' + n%30,
			       'Present', now(), 1, false, false, false, false, gen_random_uuid()
			FROM unnest($1::uuid[]) school CROSS JOIN generate_series(1,30000) n;
			"""))
		{
			seed.Parameters.AddWithValue(new[] { First, Second });
			await seed.ExecuteNonQueryAsync();
		}

		await using var grant = owner.CreateCommand("""
			GRANT SELECT, INSERT, UPDATE, DELETE ON pilot_entries TO pilot_app;
			GRANT SELECT ON pilot_entries TO pilot_worker;
			ANALYZE pilot_entries;
			""");
		await grant.ExecuteNonQueryAsync();
		await SampleAsync(app, false);
		await using var enable = owner.CreateCommand("""
			ALTER TABLE pilot_entries ENABLE ROW LEVEL SECURITY;
			ALTER TABLE pilot_entries FORCE ROW LEVEL SECURITY;
			CREATE POLICY school ON pilot_entries TO pilot_app, pilot_worker
			USING ("TenantId" = nullif(current_setting('pilot.school', true), '')::uuid)
			WITH CHECK ("TenantId" = nullif(current_setting('pilot.school', true), '')::uuid);
			""");
		await enable.ExecuteNonQueryAsync();

		await AssertEmptyAsync(owner);
		await AssertEmptyAsync(worker);
		var pid = await AssertEmptyAsync(app);
		await Task.WhenAll(CheckAsync(app, First, pid, true), CheckAsync(worker, Second, null, true));
		await CheckAsync(app, Second, pid, false);
		Assert.Equal(pid, await AssertEmptyAsync(app));
		await AssertEmptyAsync(worker);
		await using (var workerConnection = await worker.OpenConnectionAsync())
		{
			await using var tx = await workerConnection.BeginTransactionAsync();
			await SetSchoolAsync(workerConnection, Second);
			await using var change = new NpgsqlCommand("DELETE FROM pilot_entries", workerConnection);
			var denied = await Assert.ThrowsAsync<PostgresException>(() => change.ExecuteNonQueryAsync());
			Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
			await tx.RollbackAsync();
		}

		await using (var connection = await app.OpenConnectionAsync())
		{
			await using var tx = await connection.BeginTransactionAsync();
			await SetSchoolAsync(connection, First);
			await using var change = new NpgsqlCommand(
				"""UPDATE pilot_entries SET "TenantId" = $1 WHERE "TenantId" = $2""", connection);
			change.Parameters.AddWithValue(Second);
			change.Parameters.AddWithValue(First);
			var denied = await Assert.ThrowsAsync<PostgresException>(() => change.ExecuteNonQueryAsync());
			Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
			await tx.RollbackAsync();
		}
		Assert.Equal(pid, await AssertEmptyAsync(app));
		await using var alter = owner.CreateCommand(
			"ALTER TABLE pilot_entries ADD COLUMN migration_marker boolean DEFAULT false");
		await alter.ExecuteNonQueryAsync();
		await CheckAsync(app, First, pid, true);
		await SampleAsync(app, true);
	}

	private static async Task SetSchoolAsync(NpgsqlConnection connection, Guid school)
	{
		await using var cmd = new NpgsqlCommand("SELECT set_config('pilot.school', $1, true)", connection);
		cmd.Parameters.AddWithValue(school.ToString());
		await cmd.ExecuteNonQueryAsync();
	}

	private static async Task<int> AssertEmptyAsync(NpgsqlDataSource source)
	{
		await using var connection = await source.OpenConnectionAsync();
		await using var cmd = new NpgsqlCommand("SELECT count(*) FROM pilot_entries", connection);
		Assert.Equal(0L, await cmd.ExecuteScalarAsync());
		return connection.ProcessID;
	}

	private static async Task CheckAsync(NpgsqlDataSource source, Guid school, int? pid, bool commit)
	{
		await using var connection = await source.OpenConnectionAsync();
		if (pid.HasValue) Assert.Equal(pid.Value, connection.ProcessID);
		await using var tx = await connection.BeginTransactionAsync();
		await SetSchoolAsync(connection, school);
		await using var query = new NpgsqlCommand("""
			SELECT count(*) = 30000 AND bool_and("TenantId" = $1) FROM pilot_entries
			""", connection);
		query.Parameters.AddWithValue(school);
		Assert.Equal(true, await query.ExecuteScalarAsync());
		if (pid.HasValue)
		{
			await using var edit = new NpgsqlCommand("""
				UPDATE pilot_entries SET "Late" = true WHERE "SchoolDate" = DATE '2026-01-10'
				""", connection);
			Assert.Equal(1000, await edit.ExecuteNonQueryAsync());
			await using var delete = new NpgsqlCommand("""DELETE FROM pilot_entries WHERE "TenantId" <> $1""", connection);
			delete.Parameters.AddWithValue(school);
			Assert.Equal(0, await delete.ExecuteNonQueryAsync());
		}
		if (commit) await tx.CommitAsync();
		else await tx.RollbackAsync();
		await using var check = new NpgsqlCommand("SELECT count(*) FROM pilot_entries", connection);
		Assert.Equal(0L, await check.ExecuteScalarAsync());
	}

	private async Task SampleAsync(NpgsqlDataSource source, bool protectedTable)
	{
		var times = new double[100];
		for (var i = -10; i < times.Length; i++)
		{
			var school = i % 2 == 0 ? First : Second;
			var start = Stopwatch.GetTimestamp();
			await using var connection = await source.OpenConnectionAsync();
			await using var transaction = await connection.BeginTransactionAsync();
			if (protectedTable) await SetSchoolAsync(connection, school);
			await using var query = new NpgsqlCommand("""
				SELECT count(*) FROM pilot_entries
				WHERE "TenantId" = $1 AND "SchoolDate" = DATE '2026-01-10' AND NOT "IsDeleted"
				""", connection);
			query.Parameters.AddWithValue(school);
			Assert.Equal(1000L, await query.ExecuteScalarAsync());
			await transaction.CommitAsync();
			if (i >= 0) times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
		}
		Array.Sort(times);
		output.WriteLine(FormattableString.Invariant(
			$"Attendance pilot RLS={protectedTable} samples=100 concurrency=1 p50={times[49]:F2}ms p95={times[94]:F2}ms p99={times[98]:F2}ms"));
	}
}
