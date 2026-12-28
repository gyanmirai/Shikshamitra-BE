using System;
using System.Data;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class EfCorePayrollInputRevisionStore(IDbContextProvider<ShikshaMitraDbContext> provider, ICurrentTenant tenant)
	: IPayrollInputRevisionStore, ITransientDependency
{
	public async Task<Guid> ReadAsync()
	{
		var db = await provider.GetDbContextAsync();
		var tenantKey = tenant.Id ?? Guid.Empty;
		return await db.Set<PayrollInputRevision>().AsNoTracking().Where(x => x.Id == tenantKey)
			.Select(x => x.Revision).FirstOrDefaultAsync();
	}

	public async Task<Guid> ReadMonthAsync(string month)
	{
		var db = await provider.GetDbContextAsync();
		var tenantId = tenant.Id;
		var tenantKey = tenantId ?? Guid.Empty;
		var versions = await db.PayrollInputRevisions.Where(x => x.Id == tenantKey)
			.Select(x => new { Shared = true, x.Revision })
			.Concat(db.PayrollMonthRevisions.Where(x => x.TenantId == tenantId && x.Month == month)
				.Select(x => new { Shared = false, x.Revision }))
			.ToListAsync();
		var shared = versions.SingleOrDefault(x => x.Shared)?.Revision ?? Guid.Empty;
		var period = versions.SingleOrDefault(x => !x.Shared)?.Revision ?? Guid.Empty;
		if (period == Guid.Empty) return shared;
		// Keep the GUID contract, binding both independent revisions in one consistent database read.
		return new Guid(SHA256.HashData([.. shared.ToByteArray(), .. period.ToByteArray()]).AsSpan(0, 16));
	}

	public async Task<Guid> LockMonthAsync(string month)
	{
		// Global policy changes and payroll commands take the school lock first. Ordinary monthly writes
		// need only their period row, so simultaneous attendance saves in different months can proceed.
		await LockSchoolAsync();
		if (tenant.Id is not { } tenantId) return await ReadAsync();
		var db = await provider.GetDbContextAsync();
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO "HR_PayrollMonthRevisions" ("TenantId", "Month", "Revision")
			VALUES ({tenantId}, {month}, {Guid.Empty})
			ON CONFLICT ("TenantId", "Month") DO UPDATE SET "Revision" = "HR_PayrollMonthRevisions"."Revision"
			""");
		return await ReadMonthAsync(month);
	}

	public async Task<Guid> LockAsync()
	{
		await LockSchoolAsync();
		return await ReadAsync();
	}

	public async Task LockSchoolAsync(bool forDevicePunch = false)
	{
		var db = await provider.GetDbContextAsync();
		var transaction = db.Database.CurrentTransaction
			?? throw new InvalidOperationException("Payroll freshness fencing requires a transaction.");
		var id = tenant.Id ?? Guid.Empty;
		// PostgreSQL locks the conflicting row before testing WHERE. Only device punches can
		// skip the rewrite. Payroll settings writers must invalidate older submission snapshots.
		var rewrite = !forDevicePunch || !db.Database.IsNpgsql() ||
			transaction.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted;
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO "HR_PayrollInputRevisions" ("Id", "TenantId", "Revision")
			VALUES ({id}, {tenant.Id}, {Guid.Empty})
			ON CONFLICT ("Id") DO UPDATE SET "Revision" = "HR_PayrollInputRevisions"."Revision"
			WHERE {rewrite}
			""");
	}
}
