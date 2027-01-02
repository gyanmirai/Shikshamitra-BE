using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using NSubstitute;
using ShikshaMitra.Diagnostics;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Traits;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[TestModule(TestTraits.Modules.HR)]
public class AttendanceSummaryPlan_Tests
{
	[Fact]
	public async Task Preparation_passes_the_token_and_disposes_without_requesting_a_row()
	{
		using var source = new CancellationTokenSource();
		var query = Substitute.For<IQueryable<int>, IAsyncEnumerable<int>>();
		var enumerator = Substitute.For<IAsyncEnumerator<int>>();
		((IAsyncEnumerable<int>)query).GetAsyncEnumerator(source.Token).Returns(enumerator);

		await AttendanceSummaryRead.PrepareAsync(query, source.Token);

		await enumerator.Received(1).DisposeAsync();
		_ = enumerator.DidNotReceive().MoveNextAsync();
		source.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
			AttendanceSummaryRead.PrepareAsync(query, source.Token).AsTask());
		((IAsyncEnumerable<int>)query).Received(1).GetAsyncEnumerator(source.Token);
	}

	[Fact]
	public async Task Summary_plans_prepare_without_opening_or_executing_and_accept_live_parameters()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		var compilations = 0;
		using var cache = new MemoryCache(new MemoryCacheOptions());
		// No connection string. Detect attempted opens and commands as well as completed ones.
		var options = new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql()
			.UseMemoryCache(cache)
			.LogTo((id, _) => id == CoreEventId.QueryCompilationStarting || id == RelationalEventId.ConnectionOpening ||
				id == RelationalEventId.CommandExecuting, data =>
			{
				Assert.Equal(CoreEventId.QueryCompilationStarting, data.EventId);
				compilations++;
			}).Options;
		var manager = Substitute.For<IUnitOfWorkManager>();
		var unit = Substitute.For<IUnitOfWork>();
		unit.Items.Returns(new Dictionary<string, object>());
		unit.Options.Returns(new AbpUnitOfWorkOptions { IsTransactional = false });
		manager.Begin(Arg.Any<AbpUnitOfWorkOptions>(), true).Returns(unit);
		manager.Current.Returns(unit);
		using var read = AttendanceSummaryRead.Begin(manager);
		await using var warmup = new ShikshaMitraDbContext(options, manager);
		_ = warmup.Model.GetRelationalModel();
		var lazy = Substitute.For<IAbpLazyServiceProvider>();
		var filters = Substitute.For<IDataFilter>();
		filters.IsEnabled<ISoftDelete>().Returns(true);
		filters.IsEnabled<IMultiTenant>().Returns(true);
		var tenant = Substitute.For<ICurrentTenant>();
		lazy.LazyGetRequiredService<IDataFilter>().Returns(filters);
		lazy.LazyGetRequiredService<ICurrentTenant>().Returns(tenant);
		warmup.LazyServiceProvider = lazy;
		lazy.LazyGetRequiredService<IEntityChangeTrackingProvider>().Returns(Substitute.For<IEntityChangeTrackingProvider>());

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
			AttendanceSummaryPlans.PrepareAsync(warmup, new CancellationToken(true)));
		Assert.Equal(0, compilations);
		await AttendanceSummaryPlans.PrepareAsync(warmup, default);
		// Nine summary shapes plus the selected employee, full punches and policy proof.
		Assert.Equal(12, compilations);
		Assert.Empty(warmup.ChangeTracker.Entries());

		await CheckSchoolAsync(Guid.NewGuid());
		await CheckSchoolAsync(Guid.NewGuid());

		async Task CheckSchoolAsync(Guid school)
		{
			tenant.Id.Returns(school);
			await using var db = new ShikshaMitraDbContext(options, manager);
			Assert.Same(warmup.Model, db.Model);
			db.LazyServiceProvider = lazy;
			var contexts = Substitute.For<IDbContextProvider<ShikshaMitraDbContext>>();
			contexts.GetDbContextAsync().Returns(db);

			// ABP explicitly adds AsTracking even when the compact model defaults to NoTracking.
			async Task<IQueryable<T>> RepositoryQueryAsync<T>() where T : class, IEntity<Guid>
			{
				var repository = new EfCoreRepository<ShikshaMitraDbContext, T, Guid>(contexts) { LazyServiceProvider = lazy };
				var query = await repository.GetQueryableAsync();
				Assert.Equal(nameof(EntityFrameworkQueryableExtensions.AsTracking),
					Assert.IsAssignableFrom<MethodCallExpression>(query.Expression).Method.Name);
				return query;
			}

			var first = new DateOnly(2026, 4, 1);
			var last = first.AddDays(12);
			var employee = Guid.NewGuid();
			var scope = new HrEmployeeScopeOptions { ActiveOnOrAfter = first, JoinedOnOrBefore = last };
			var employees = HrEmployeeScopedQueryBuilder.ApplyLifecycleFilter(await RepositoryQueryAsync<Employee>(), scope);
			await AttendanceSummaryRead.PrepareAsync(AttendanceRegisterRowReader.ProjectEmployees(employees), default);
			await AttendanceSummaryRead.PrepareAsync(HrEmployeeScopeQueryService.StageRows(
				await RepositoryQueryAsync<EmployeeOrganizationAssignment>(), [employee]), default);
			var marks = AttendanceRegisterRowReader.Period(db.Set<EmployeeAttendance>().AsNoTracking(), first, last);
			await AttendanceSummaryRead.PrepareAsync(AttendanceRegisterRowReader.Counts(marks, [employee], first,
				AttendanceCaptureMode.Integrated), default);
			await AttendanceSummaryRead.PrepareAsync(AttendanceRegisterRowReader.Punches(
				AttendanceRegisterRowReader.Daily(marks, [employee]), true, false, false), default);
			await AttendanceSummaryRead.PrepareAsync(AttendanceLockReader.LockRows(await RepositoryQueryAsync<SalarySlip>(),
				await RepositoryQueryAsync<PayrollRunItemSnapshot>(), await RepositoryQueryAsync<StaffAttendanceDayLock>(),
				[employee], ["2026-04"], [first, last], false), default);
			await EfCoreAttendanceSummaryCalendarReader.PreparePlansAsync(db, first, last, Guid.NewGuid(), [Guid.NewGuid()], default);
			await AttendanceSummaryRead.PrepareAsync(AttendanceRegisterRowReader.ProjectEmployees(
				AttendanceRegisterRowReader.ForEmployee(employees, employee)), default);
			await AttendanceSummaryRead.PrepareAsync(AttendanceRegisterRowReader.Punches(
				AttendanceRegisterRowReader.Daily(marks, [employee]), false, false, false), default);
			await EfCoreAttendanceRegisterPolicyReader.PreparePlanAsync(db, employee, first, last, default);
			Assert.Equal(12, compilations);
			Assert.Empty(db.ChangeTracker.Entries());
		}
	}
}
