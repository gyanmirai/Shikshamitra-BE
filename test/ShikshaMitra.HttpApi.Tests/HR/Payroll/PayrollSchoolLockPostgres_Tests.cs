using System;
using System.Data;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
public class PayrollSchoolLockPostgres_Tests
{
	[PayrollPostgresFact]
	public async Task School_fence_blocks_competing_writers_without_rewriting_the_read_committed_row()
	{
		using var factory = new PayrollPostgresTestFactory();
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var school = Guid.NewGuid();
		var revision = Guid.NewGuid();
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var contexts = services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>();
		var store = services.GetRequiredService<IPayrollInputRevisionStore>();
		IUnitOfWork Begin(IsolationLevel level) => units.Begin(
			new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = level }, requiresNew: true);

		using (var first = Begin(IsolationLevel.ReadCommitted))
		{
			await store.LockSchoolAsync(forDevicePunch: true);
			var db = await contexts.GetDbContextAsync();
			// The first lock creates an empty revision. Give it a non-default value to detect resets.
			(await db.Database.ExecuteSqlInterpolatedAsync($"""
				UPDATE "HR_PayrollInputRevisions" SET "Revision" = {revision}
				WHERE "Id" = {school} AND "TenantId" = {school} AND "Revision" = {Guid.Empty}
				""")).ShouldBe(1);
			await first.CompleteAsync();
		}

		await using var peer = new NpgsqlConnection(Environment.GetEnvironmentVariable("PAYROLL_TEST_POSTGRES"));
		await peer.OpenAsync();
		await using var probe = new NpgsqlCommand("""
			SELECT xmin::text FROM "HR_PayrollInputRevisions"
			WHERE "Id" = @school AND "Revision" = @revision FOR UPDATE NOWAIT
			""", peer);
		probe.Parameters.AddWithValue("school", school);
		probe.Parameters.AddWithValue("revision", revision);
		var original = (await probe.ExecuteScalarAsync()).ShouldBeOfType<string>();
		foreach (var (level, device) in new[]
		{
			(IsolationLevel.ReadCommitted, true),
			(IsolationLevel.RepeatableRead, true),
			(IsolationLevel.ReadCommitted, false)
		})
		{
			using var unit = Begin(level);
			if (device) await store.LockSchoolAsync(forDevicePunch: true);
			else (await store.LockAsync()).ShouldBe(revision);
			(await store.ReadAsync()).ShouldBe(revision);
			var db = await contexts.GetDbContextAsync();
			var version = await db.Database.SqlQuery<string>($"""
				SELECT xmin::text AS "Value" FROM "HR_PayrollInputRevisions" WHERE "Id" = {school}
				""").SingleAsync();
			if (device && level == IsolationLevel.ReadCommitted) version.ShouldBe(original);
			else version.ShouldNotBe(original);

			var conflict = await Should.ThrowAsync<PostgresException>(() => probe.ExecuteScalarAsync());
			conflict.SqlState.ShouldBe(PostgresErrorCodes.LockNotAvailable);
			await unit.RollbackAsync();
			(await probe.ExecuteScalarAsync()).ShouldBe(original);
		}
	}
}
