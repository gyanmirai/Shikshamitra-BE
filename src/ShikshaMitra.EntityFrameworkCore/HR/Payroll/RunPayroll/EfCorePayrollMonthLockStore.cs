using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class EfCorePayrollMonthLockStore(
	IDbContextProvider<ShikshaMitraDbContext> dbContextProvider,
	IRepository<PayrollMonthLock, Guid> payrollMonthLockRepository,
	IDataFilter<IMultiTenant> multiTenantFilter,
	IGuidGenerator guidGenerator,
	IClock clock,
	IAsyncQueryableExecuter asyncExecuter)
	: IPayrollMonthLockStore, ITransientDependency
{
	private static readonly string EmptyJson = "{}";
	public async Task<bool> TryAcquireAsync(Guid? tenantId, string monthYear, Guid ownerId, TimeSpan leaseDuration)
	{
		var db = await dbContextProvider.GetDbContextAsync();
		if (db.Database.IsNpgsql())
			return await TryAcquirePostgreSqlAsync(db, tenantId, monthYear, ownerId, leaseDuration);
		return await TryAcquireFallbackAsync(tenantId, monthYear, ownerId, leaseDuration);
	}

	public async Task<bool> TryRenewAsync(Guid? tenantId, string monthYear, Guid ownerId, TimeSpan leaseDuration)
	{
		var db = await dbContextProvider.GetDbContextAsync();
		if (db.Database.IsNpgsql())
		{
			var durationSeconds = leaseDuration.TotalSeconds;
			var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
				UPDATE "HR_PayrollMonthLocks"
				SET "ExpiresAt" = now() + make_interval(secs => {durationSeconds})
				WHERE "TenantId" IS NOT DISTINCT FROM {tenantId}
					AND "MonthYear" = {monthYear}
					AND "OwnerId" = {ownerId}
					AND "ExpiresAt" > now()
				""");
			return updated == 1;
		}

		using var _ = multiTenantFilter.Disable();
		var query = await payrollMonthLockRepository.GetQueryableAsync();
		var lease = await asyncExecuter.FirstOrDefaultAsync(query.Where(x =>
			x.MonthYear == monthYear &&
			x.TenantId == tenantId &&
			x.OwnerId == ownerId));
		var now = clock.Now;
		if (lease == null || lease.ExpiresAt <= now) return false;
		lease.Renew(now.Add(leaseDuration));
		await payrollMonthLockRepository.UpdateAsync(lease, autoSave: true);
		return true;
	}

	public async Task ReleaseAsync(Guid? tenantId, string monthYear, Guid ownerId)
	{
		var db = await dbContextProvider.GetDbContextAsync();
		if (db.Database.IsNpgsql())
		{
			await db.Database.ExecuteSqlInterpolatedAsync($"""
				DELETE FROM "HR_PayrollMonthLocks"
				WHERE "TenantId" IS NOT DISTINCT FROM {tenantId}
					AND "MonthYear" = {monthYear}
					AND "OwnerId" = {ownerId}
				""");
			return;
		}

		using var _ = multiTenantFilter.Disable();
		var query = await payrollMonthLockRepository.GetQueryableAsync();
		var existing = await asyncExecuter.FirstOrDefaultAsync(query.Where(x =>
			x.MonthYear == monthYear && x.TenantId == tenantId && x.OwnerId == ownerId));
		if (existing != null) await payrollMonthLockRepository.DeleteAsync(existing, autoSave: true);
	}

	private async Task<bool> TryAcquirePostgreSqlAsync(
		ShikshaMitraDbContext db,
		Guid? tenantId,
		string monthYear,
		Guid ownerId,
		TimeSpan leaseDuration)
	{
		var lockId = guidGenerator.Create();
		var concurrencyStamp = Guid.NewGuid().ToString("N");
		var durationSeconds = leaseDuration.TotalSeconds;

		try
		{
			if (tenantId.HasValue)
			{
				var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
					INSERT INTO "HR_PayrollMonthLocks" ("Id", "TenantId", "MonthYear", "OwnerId", "ExpiresAt", "ExtraProperties", "ConcurrencyStamp", "CreationTime")
					VALUES ({lockId}, {tenantId}, {monthYear}, {ownerId}, now() + make_interval(secs => {durationSeconds}), {EmptyJson}, {concurrencyStamp}, now())
					ON CONFLICT ("TenantId", "MonthYear") DO UPDATE
					SET "Id" = EXCLUDED."Id", "OwnerId" = EXCLUDED."OwnerId", "ExpiresAt" = EXCLUDED."ExpiresAt",
						"ExtraProperties" = EXCLUDED."ExtraProperties", "ConcurrencyStamp" = EXCLUDED."ConcurrencyStamp",
						"CreationTime" = EXCLUDED."CreationTime", "CreatorId" = NULL
					WHERE "HR_PayrollMonthLocks"."ExpiresAt" <= now()
					""");
				return affected == 1;
			}

			// Serialize null-tenant (host) acquisitions because IX_HR_PayrollMonthLocks_Tenant_Month treats NULLs as distinct.
			await db.Database.ExecuteSqlInterpolatedAsync(
				$"SELECT pg_advisory_xact_lock(hashtext('hr-payroll-month-lock-host'), hashtext({monthYear}))");
			await db.Database.ExecuteSqlInterpolatedAsync($"""
				DELETE FROM "HR_PayrollMonthLocks"
				WHERE "TenantId" IS NULL AND "MonthYear" = {monthYear} AND "ExpiresAt" <= now()
				""");
			var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
				INSERT INTO "HR_PayrollMonthLocks" (
					"Id", "TenantId", "MonthYear", "OwnerId", "ExpiresAt",
					"ExtraProperties", "ConcurrencyStamp", "CreationTime"
				)
				SELECT
					{lockId}, NULL, {monthYear}, {ownerId}, now() + make_interval(secs => {durationSeconds}),
					{EmptyJson}, {concurrencyStamp}, now()
				WHERE NOT EXISTS (
					SELECT 1 FROM "HR_PayrollMonthLocks"
					WHERE "TenantId" IS NULL AND "MonthYear" = {monthYear}
				)
				""");
			return inserted == 1;
		}
		catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
		{
			return false;
		}
		catch (DbUpdateException exception) when (
			exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
		{
			return false;
		}
	}

	private async Task<bool> TryAcquireFallbackAsync(
		Guid? tenantId,
		string monthYear,
		Guid ownerId,
		TimeSpan leaseDuration)
	{
		try
		{
			using var _ = multiTenantFilter.Disable();
			var now = clock.Now;
			var query = await payrollMonthLockRepository.GetQueryableAsync();
			var existing = await asyncExecuter.FirstOrDefaultAsync(query.Where(x =>
				x.MonthYear == monthYear &&
				x.TenantId == tenantId));

			if (existing != null)
			{
				if (existing.ExpiresAt > now) return false;
				await payrollMonthLockRepository.DeleteAsync(existing, autoSave: true);
			}
			await payrollMonthLockRepository.InsertAsync(
				new PayrollMonthLock(guidGenerator.Create(), tenantId, monthYear, ownerId, now.Add(leaseDuration)),
				autoSave: true);
			return true;
		}
		catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
		{
			return false;
		}
	}

	private static bool IsUniqueConstraintViolation(DbUpdateException exception) =>
		exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } ||
		exception.InnerException is System.Data.Common.DbException dbException &&
		dbException.Message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase);
}
