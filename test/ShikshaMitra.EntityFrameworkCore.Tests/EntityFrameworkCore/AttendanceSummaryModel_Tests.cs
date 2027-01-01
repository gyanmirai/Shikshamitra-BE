using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSubstitute;
using ShikshaMitra.EntityFrameworkCore.Groups;
using ShikshaMitra.EntityFrameworkCore.HostTenants;
using ShikshaMitra.EntityFrameworkCore.Security;
using ShikshaMitra.EntityFrameworkCore.Security.UserScope;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore;

public class AttendanceSummaryModel_Tests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Summary_and_full_models_have_distinct_caches_and_matching_school_filters(bool summaryFirst)
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		var options = new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql().Options;
		using var full = new ShikshaMitraDbContext(options);
		using var summary = new ShikshaMitraDbContext(options, ReadUnit());
		var first = summaryFirst ? summary.Model : full.Model;
		var second = summaryFirst ? full.Model : summary.Model;
		Assert.NotSame(first, second);
		Assert.Null(summary.Model.FindEntityType(typeof(HrReportRun)));
		Assert.NotNull(full.Model.FindEntityType(typeof(HrReportRun)));
		Assert.NotNull(summary.Model.FindEntityType(typeof(EmployeeAttendance)));
		Assert.NotNull(summary.Model.FindEntityType(typeof(EmployeeLeave)));
		Assert.NotNull(summary.Model.FindEntityType(typeof(EmployeeShiftAssignment)));
		Assert.NotNull(summary.Model.FindEntityType(typeof(EmployeeWorkShift)));
		Assert.NotNull(summary.Model.FindEntityType(typeof(PayrollRunItemSnapshot)));
		Assert.NotNull(summary.Model.FindEntityType(typeof(EmployeeOrganizationAssignment)));
		Assert.NotNull(summary.Model.FindEntityType(typeof(EducationMediumStage)));
		Assert.Null(summary.Model.FindEntityType(typeof(IdentityUser)));
		Assert.Null(summary.Model.FindEntityType(typeof(IdentityRole)));
		Assert.Null(summary.Model.FindEntityType(typeof(Standard)));
		Assert.Null(summary.Model.FindEntityType(typeof(EmployeeFamilyMember)));
		Assert.Null(summary.Model.FindEntityType(typeof(Employee))!.FindNavigation(nameof(Employee.Documents)));
		Assert.Equal(QueryTrackingBehavior.NoTracking, summary.ChangeTracker.QueryTrackingBehavior);
		// The full model discovers this history after ABP builds filters. ReadPolicyChangesAsync
		// scopes it explicitly in both cases. The summary also has ABP's tenant predicate.
		Assert.NotNull(summary.Model.FindEntityType(typeof(HrPolicyGroupChange)));
		EmployeeDirectoryModel_Tests.VerifyMappings(full.Model, summary.Model,
			nameof(ShikshaMitraDbContext), typeof(HrPolicyGroupChange));

		using var next = new ShikshaMitraDbContext(options, ReadUnit());
		using var write = new ShikshaMitraDbContext(options);
		Assert.Same(summary.Model, next.Model);
		Assert.Same(full.Model, write.Model);
	}

	[Fact]
	public async Task Empty_completion_honors_cancellation_and_all_save_overloads_reject_changes()
	{
		using var db = new ShikshaMitraDbContext(
			new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql().Options, ReadUnit());
		Assert.Equal(0, db.SaveChanges());
		Assert.Equal(0, await db.SaveChangesAsync());
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.SaveChangesAsync(new CancellationToken(true)));
		db.ChangeTracker.AutoDetectChangesEnabled = false;
		var day = new StaffAttendanceDayLock(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2026, 12, 1),
			Guid.NewGuid(), DateTime.UtcNow);
		db.Attach(day);
		db.Entry(day).Property(x => x.LockDate).CurrentValue = day.LockDate.AddDays(1);
		Assert.Throws<NotSupportedException>(() => db.SaveChanges());
		Assert.Throws<NotSupportedException>(() => db.SaveChanges(false));
		await Assert.ThrowsAsync<NotSupportedException>(() => db.SaveChangesAsync());
		await Assert.ThrowsAsync<NotSupportedException>(() => db.SaveChangesAsync(false));
	}

	[Fact]
	public async Task School_plans_compile_once_without_a_connection_and_accept_different_parameters()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		var compilations = 0;
		DbContextOptions<T> Options<T>() where T : DbContext => new DbContextOptionsBuilder<T>()
			.UseNpgsql().EnableServiceProviderCaching(false)
			.LogTo((id, _) => id == CoreEventId.QueryCompilationStarting || id == RelationalEventId.ConnectionOpening,
				eventData =>
				{
					Assert.Equal(CoreEventId.QueryCompilationStarting, eventData.EventId);
					compilations++;
				}).Options;

		// There is intentionally no connection string. An actual query would fail before opening.
		await using var access = new AccessReadDbContext(Options<AccessReadDbContext>());
		await using var identity = new AuthenticationDbContext(Options<AuthenticationDbContext>());
		await using var directory = new EmployeeDirectoryDbContext(Options<EmployeeDirectoryDbContext>());
		await using var register = new ShikshaMitraDbContext(Options<ShikshaMitraDbContext>(), ReadUnit());
		// Build each isolated Npgsql model first, then supply ABP's live filter services for query translation.
		_ = access.Model.GetRelationalModel();
		_ = identity.Model.GetRelationalModel();
		_ = directory.Model.GetRelationalModel();
		_ = register.Model.GetRelationalModel();
		var lazy = Substitute.For<IAbpLazyServiceProvider>();
		var filters = Substitute.For<IDataFilter>();
		filters.IsEnabled<ISoftDelete>().Returns(true);
		filters.IsEnabled<IMultiTenant>().Returns(true);
		var tenant = Substitute.For<ICurrentTenant>();
		lazy.LazyGetRequiredService<IDataFilter>().Returns(filters);
		lazy.LazyGetRequiredService<ICurrentTenant>().Returns(tenant);
		access.LazyServiceProvider = identity.LazyServiceProvider = register.LazyServiceProvider = lazy;
		directory.LazyServiceProvider = lazy;

		var stopped = new CancellationToken(canceled: true);
		await Assert.ThrowsAsync<OperationCanceledException>(() => SchoolReadPlans.PrepareAsync(access, stopped).AsTask());
		await Assert.ThrowsAsync<OperationCanceledException>(() => SchoolReadPlans.PrepareAsync(identity, stopped).AsTask());
		await Assert.ThrowsAsync<OperationCanceledException>(() => SchoolReadPlans.PrepareAsync(directory, stopped).AsTask());
		await Assert.ThrowsAsync<OperationCanceledException>(() => SchoolReadPlans.PrepareGroupsAsync(register, stopped).AsTask());
		Assert.Equal(0, compilations);
		await SchoolReadPlans.PrepareAsync(access, default);
		await SchoolReadPlans.PrepareAsync(identity, default);
		await SchoolReadPlans.PrepareAsync(directory, default);
		await SchoolReadPlans.PrepareGroupsAsync(register, default);
		Assert.Equal(4, compilations);

		var school = Guid.NewGuid();
		tenant.Id.Returns(school);
		await using var routes = EfCoreHostTenantQueryRepository.SchoolRoutes(access, school)
			.AsAsyncEnumerable().GetAsyncEnumerator();
		await using var roles = SchoolIdentityReader.AccountRoles(identity, school, Guid.NewGuid())
			.AsAsyncEnumerable().GetAsyncEnumerator();
		await using var groups = EFCoreGroupRepository.StaffGroups(register, Guid.NewGuid(), [Guid.NewGuid()])
			.AsAsyncEnumerable().GetAsyncEnumerator();
		foreach (var schoolId in new[] { school, Guid.NewGuid() })
		{
			tenant.Id.Returns(schoolId);
			await using var assignments = EfCoreUserScopeResolutionRepository
				.ActiveYearlessAssignments(directory, schoolId, Guid.NewGuid())
				.AsAsyncEnumerable().GetAsyncEnumerator();
		}
		Assert.Empty(directory.ChangeTracker.Entries());
		Assert.Equal(4, compilations);
	}

	private static IUnitOfWorkManager ReadUnit()
	{
		var manager = Substitute.For<IUnitOfWorkManager>();
		var unit = Substitute.For<IUnitOfWork>();
		unit.Items.Returns(new Dictionary<string, object>());
		unit.Options.Returns(new AbpUnitOfWorkOptions { IsTransactional = false });
		manager.Begin(Arg.Any<AbpUnitOfWorkOptions>(), true).Returns(unit);
		manager.Current.Returns(unit);
		Assert.Same(unit, AttendanceSummaryRead.Begin(manager));
		return manager;
	}
}
