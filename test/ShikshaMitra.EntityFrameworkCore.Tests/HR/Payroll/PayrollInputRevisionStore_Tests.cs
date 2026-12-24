using System;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore.Tests.HR.Payroll;

public class PayrollInputRevisionStore_Tests : ShikshaMitraEntityFrameworkCoreTestBase
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Revision_query_executes_for_host_and_tenant(bool hasTenant)
	{
		using var tenant = GetRequiredService<ICurrentTenant>().Change(hasTenant ? Guid.NewGuid() : null);
		await WithUnitOfWorkAsync(async () =>
		{
			var revision = await GetRequiredService<IPayrollInputRevisionStore>().ReadAsync();
			revision.ShouldBe(Guid.Empty);
		});
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Manual_adjustments_advance_only_the_school_and_month_being_written(bool useAsync)
	{
		var currentTenant = GetRequiredService<ICurrentTenant>();
		var provider = GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>();
		var store = GetRequiredService<IPayrollInputRevisionStore>();
		var tenantId = Guid.NewGuid();
		using (currentTenant.Change(tenantId))
		{
			await WithUnitOfWorkAsync(async () =>
			{
				var db = await provider.GetDbContextAsync();
				db.Set<PayrollAdjustment>().Add(new PayrollAdjustment(Guid.NewGuid(), tenantId, "2026-05",
					Guid.NewGuid(), "Synthetic bonus", 100m, true, "Verification"));
				if (useAsync) await db.SaveChangesAsync();
				else db.SaveChanges();
				var may = await store.ReadMonthAsync("2026-05");
				may.ShouldNotBe(Guid.Empty);
				(await store.ReadMonthAsync("2026-06")).ShouldBe(Guid.Empty);
				var fence = new PayrollInputRevision(tenantId);
				db.PayrollInputRevisions.Add(fence);
				var shared = Guid.NewGuid();
				db.Entry(fence).Property(x => x.Revision).CurrentValue = shared;
				await db.SaveChangesAsync();
				(await store.ReadMonthAsync("2026-05")).ShouldNotBe(may);
				(await store.ReadMonthAsync("2026-06")).ShouldBe(shared);
			});
		}
		using (currentTenant.Change(Guid.NewGuid()))
		{
			await WithUnitOfWorkAsync(async () => (await store.ReadMonthAsync("2026-05")).ShouldBe(Guid.Empty));
		}
	}

	[Fact]
	public async Task Revision_reads_only_current_tenant_fence()
	{
		var currentTenant = GetRequiredService<ICurrentTenant>();
		var provider = GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>();
		var store = GetRequiredService<IPayrollInputRevisionStore>();
		var tenantId = Guid.NewGuid();
		var expected = Guid.NewGuid();
		using (currentTenant.Change(tenantId))
		{
			await WithUnitOfWorkAsync(async () =>
			{
				var db = await provider.GetDbContextAsync();
				var fence = new PayrollInputRevision(tenantId);
				db.PayrollInputRevisions.Add(fence);
				db.Entry(fence).Property(x => x.Revision).CurrentValue = expected;
				await db.SaveChangesAsync();
				(await store.ReadAsync()).ShouldBe(expected);
			});
		}
		using (currentTenant.Change(Guid.NewGuid()))
		{
			await WithUnitOfWorkAsync(async () => (await store.ReadAsync()).ShouldBe(Guid.Empty));
		}
	}
}
