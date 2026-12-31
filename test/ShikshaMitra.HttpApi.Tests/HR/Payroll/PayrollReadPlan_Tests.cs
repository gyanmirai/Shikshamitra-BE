using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using NSubstitute;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.Infrastructure.Traits;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

[TestModule(TestTraits.Modules.HR)]
public class PayrollReadPlan_Tests
{
	[Fact]
	public async Task Preparation_reuses_statutory_queries_without_opening_a_connection_or_fetching_rows()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		var compilations = 0;
		using var cache = new MemoryCache(new MemoryCacheOptions());
		var options = new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql()
			.UseMemoryCache(cache)
			.LogTo((id, _) => id == CoreEventId.QueryCompilationStarting || id == RelationalEventId.ConnectionOpening ||
				id == RelationalEventId.CommandExecuting, data =>
			{
				Assert.Equal(CoreEventId.QueryCompilationStarting, data.EventId);
				compilations++;
			}).Options;
		var lazy = Substitute.For<IAbpLazyServiceProvider>();
		var filters = Substitute.For<IDataFilter>();
		filters.IsEnabled<ISoftDelete>().Returns(true);
		filters.IsEnabled<IMultiTenant>().Returns(true);
		var tenant = Substitute.For<ICurrentTenant>();
		lazy.LazyGetRequiredService<IDataFilter>().Returns(filters);
		lazy.LazyGetRequiredService<ICurrentTenant>().Returns(tenant);

		await using var db = new ShikshaMitraDbContext(options);
		_ = db.Model.GetRelationalModel();
		db.LazyServiceProvider = lazy;
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => EfCorePayrollStatutoryReadStore.PrepareAsync(
			db, Guid.Empty, DateTime.UnixEpoch, [Guid.Empty], new CancellationToken(true)));
		Assert.Equal(0, compilations);
		await EfCorePayrollStatutoryReadStore.PrepareAsync(db, Guid.Empty, DateTime.UnixEpoch, [Guid.Empty], default);
		await EfCorePayrollCompensationReadStore.PrepareAsync(db, Guid.Empty, DateTime.UnixEpoch, [Guid.Empty], default);
		Assert.Equal(17, compilations);
		foreach (var school in new[] { Guid.NewGuid(), Guid.NewGuid() })
		{
			tenant.Id.Returns(school);
			await using var live = new ShikshaMitraDbContext(options);
			Assert.Same(db.Model, live.Model);
			live.LazyServiceProvider = lazy;
			await EfCorePayrollStatutoryReadStore.PrepareAsync(live, school, DateTime.UtcNow, [Guid.NewGuid(), Guid.NewGuid()], default);
			await EfCorePayrollCompensationReadStore.PrepareAsync(live, school, DateTime.UtcNow, [Guid.NewGuid(), Guid.NewGuid()], default);
			Assert.Equal(17, compilations);
			Assert.Empty(live.ChangeTracker.Entries());
		}
	}
}
