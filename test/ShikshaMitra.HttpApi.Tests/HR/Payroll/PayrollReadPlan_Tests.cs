using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using NSubstitute;
using ShikshaMitra.Employees;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.Infrastructure.Traits;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

[TestModule(TestTraits.Modules.HR)]
public class PayrollReadPlan_Tests
{
	private static IUnitOfWorkManager EditorScope()
	{
		var units = Substitute.For<IUnitOfWorkManager>();
		var unit = Substitute.For<IUnitOfWork>();
		unit.Items.Returns(new System.Collections.Generic.Dictionary<string, object>());
		unit.Options.Returns(new AbpUnitOfWorkOptions { IsTransactional = false });
		units.Begin(Arg.Any<AbpUnitOfWorkOptions>(), true).Returns(unit);
		units.Current.Returns(unit);
		SalaryEditorRead.Begin(units);
		return units;
	}

	[Fact]
	public async Task Editor_scope_has_separate_mappings_and_rejects_changes()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var cache = new MemoryCache(new MemoryCacheOptions());
		var options = new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql()
			.EnableServiceProviderCaching(false).UseMemoryCache(cache).Options;
		await using var regular = new ShikshaMitraDbContext(options);
		var units = EditorScope();
		await using var read = new ShikshaMitraDbContext(options, units);
		Assert.NotSame(regular.Model, read.Model);
		Assert.Equal(QueryTrackingBehavior.NoTracking, read.ChangeTracker.QueryTrackingBehavior);
		Assert.True(read.Model.GetEntityTypes().Count() < regular.Model.GetEntityTypes().Count());
		Assert.NotEmpty(read.Model.FindEntityType(typeof(Employee))!.GetDeclaredQueryFilters());
		Assert.NotEmpty(read.Model.FindEntityType(typeof(EmployeeCompensationRevision))!.GetDeclaredQueryFilters());
		units.Current!.Options.Returns(new AbpUnitOfWorkOptions { IsTransactional = true });
		await using var write = new ShikshaMitraDbContext(options, units);
		Assert.Same(regular.Model, write.Model);
		read.Add(new EsiPolicy(Guid.NewGuid(), Guid.NewGuid(), "Test", "TEST"));
		Assert.Throws<NotSupportedException>(() => read.SaveChanges());
		await Assert.ThrowsAsync<NotSupportedException>(() => read.SaveChangesAsync());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Preparation_reuses_statutory_queries_without_opening_a_connection_or_fetching_rows(bool editor)
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		var compilations = 0;
		using var cache = new MemoryCache(new MemoryCacheOptions());
		var options = new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql()
			.EnableServiceProviderCaching(false).UseMemoryCache(cache)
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

		var units = editor ? EditorScope() : null;
		await using var db = new ShikshaMitraDbContext(options, units);
		_ = db.Model.GetRelationalModel();
		db.LazyServiceProvider = lazy;
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => EfCorePayrollStatutoryReadStore.PrepareAsync(
			db, Guid.Empty, DateTime.UnixEpoch, [Guid.Empty], new CancellationToken(true)));
		Assert.Equal(0, compilations);
		await EfCorePayrollStatutoryReadStore.PrepareAsync(db, Guid.Empty, DateTime.UnixEpoch, [Guid.Empty], default);
		await EfCorePayrollCompensationReadStore.PrepareAsync(db, Guid.Empty, DateTime.UnixEpoch, [Guid.Empty], default);
		await EfCoreEmployeeRepository.PrepareAccessAsync(db, Guid.Empty, default);
		await EfCoreSalaryTemplateReadStore.PrepareActiveAsync(db, default);
		await SchoolReadPlans.CompileAsync(EmployeeProfileProjection.ById(db.Set<Employee>().AsNoTracking(), Guid.Empty), default);
		Assert.Equal(20, compilations);
		foreach (var school in new[] { Guid.NewGuid(), Guid.NewGuid() })
		{
			tenant.Id.Returns(school);
			await using var live = new ShikshaMitraDbContext(options, units);
			Assert.Same(db.Model, live.Model);
			live.LazyServiceProvider = lazy;
			await EfCorePayrollStatutoryReadStore.PrepareAsync(live, school, DateTime.UtcNow, [Guid.NewGuid(), Guid.NewGuid()], default);
			await EfCorePayrollCompensationReadStore.PrepareAsync(live, school, DateTime.UtcNow, [Guid.NewGuid(), Guid.NewGuid()], default);
			await EfCoreEmployeeRepository.PrepareAccessAsync(live, Guid.NewGuid(), default);
			await EfCoreSalaryTemplateReadStore.PrepareActiveAsync(live, default);
			await SchoolReadPlans.CompileAsync(EmployeeProfileProjection.ById(live.Set<Employee>().AsNoTracking(), Guid.NewGuid()), default);
			Assert.Equal(20, compilations);
			Assert.Empty(live.ChangeTracker.Entries());
		}
	}
}
