using Autofac;
using Castle.DynamicProxy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Security.UserScope;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Security)]
public class UserScopeHierarchyActivation_Tests(ShikshaMitraApiTestFactory factory)
{
	private static readonly Guid UserId = Guid.Parse(TestAuthHandler.TestUserId);
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);

	[Fact]
	public async Task Year_picker_reads_identity_without_credentials_or_reporting_and_assignment_rows()
	{
		using var scope = Without();
		using var tenant = scope.Resolve<ICurrentTenant>().Change(TenantId);
		using var principal = SignIn(scope);
		using var unit = scope.Resolve<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var db = await scope.Resolve<IDbContextProvider<AuthenticationDbContext>>().GetDbContextAsync();
		using var reads = new SelectCommandCapture(string.Empty, connection: db.Database.GetDbConnection());

		var picker = await scope.Resolve<IUserScopeAppService>().GetUserScopeHierarchyAsync(UserId, yearsOnly: true);

		Assert.Equal(UserId, picker.UserId);
		Assert.Equal(2, reads.Commands.Count);
		Assert.Contains(reads.Commands, sql => sql.Contains("AbpUsers", StringComparison.Ordinal));
		Assert.Contains(reads.Commands, sql => sql.Contains("AbpUserRoles", StringComparison.Ordinal));
		Assert.Contains(reads.Commands, sql => sql.Contains("academic_Years", StringComparison.Ordinal));
		Assert.DoesNotContain(reads.Commands, sql =>
			sql.Contains("AppEmployees", StringComparison.Ordinal) ||
			sql.Contains("UserScopeAssignments", StringComparison.Ordinal) ||
			sql.Contains("PasswordHash", StringComparison.Ordinal));
		await unit.CompleteAsync();
	}

	[Fact]
	public async Task Year_picker_and_full_tree_skip_assignment_writes_and_generic_child_repositories()
	{
		using var scope = Without(typeof(UserScopeAssignmentManager), typeof(EmployeeOrganizationAssignmentSyncer),
			typeof(IUserScopeAssignmentRepository), typeof(IRepository<UserScopeAssignment, Guid>), typeof(IIdentityUserRepository),
			typeof(IUserScopeWriteLock), typeof(IRepository<EducationBoard, Guid>), typeof(IRepository<EducationMedium, Guid>),
			typeof(IRepository<EducationMediumStage, Guid>), typeof(IRepository<Standard, Guid>), typeof(IRepository<Division, Guid>));
		using var tenant = scope.Resolve<ICurrentTenant>().Change(TenantId);
		using var principal = SignIn(scope);
		var service = scope.Resolve<IUserScopeAppService>();

		var picker = await service.GetUserScopeHierarchyAsync(UserId, yearsOnly: true);
		var tree = await service.GetUserScopeHierarchyAsync(UserId);
		Assert.NotEmpty(picker.AccessibleHierarchy);
		Assert.Equal(tree.IsAdmin, picker.IsAdmin);
		Assert.Equal(tree.UserName, picker.UserName);
		Assert.Equal(tree.Email, picker.Email);
		Assert.Equal(tree.AccessibleHierarchy.Select(year => (year.AcademicYearId, year.AcademicYearName)),
			picker.AccessibleHierarchy.Select(year => (year.AcademicYearId, year.AcademicYearName)));
		Assert.All(picker.AccessibleHierarchy, year =>
		{
			Assert.False(year.HasFullBoardAccess);
			Assert.Empty(year.Boards);
		});
	}

	[Fact]
	public async Task Filtered_year_picker_and_full_board_access_skip_the_child_store_but_return_distinct_flags()
	{
		using var scope = Without(typeof(IUserScopeHierarchyReadStore));
		using var tenant = scope.Resolve<ICurrentTenant>().Change(TenantId);
		using var principal = SignIn(scope);
		var service = scope.Resolve<IUserScopeAppService>();

		var picker = await service.GetUserScopeHierarchyAsync(UserId, factory.SeededAcademicYearId, yearsOnly: true);
		var year = Assert.Single(picker.AccessibleHierarchy);
		Assert.Equal(factory.SeededAcademicYearId, year.AcademicYearId);
		Assert.False(year.HasFullBoardAccess);
		Assert.Empty(year.Boards);

		var full = await service.GetUserScopeHierarchyAsync(UserId, factory.SeededAcademicYearId);
		var fullYear = Assert.Single(full.AccessibleHierarchy);
		Assert.Equal(year.AcademicYearId, fullYear.AcademicYearId);
		Assert.True(fullYear.HasFullBoardAccess);
		Assert.Empty(fullYear.Boards);
	}

	[Fact]
	public async Task Hierarchy_store_keeps_interception_cancellation_and_tenant_filters()
	{
		using var scope = Without(typeof(UserScopeAssignmentManager));
		var currentTenant = scope.Resolve<ICurrentTenant>();
		using var tenant = currentTenant.Change(TenantId);
		var store = scope.Resolve<IUserScopeHierarchyReadStore>();
		var proxy = Assert.IsAssignableFrom<IProxyTargetAccessor>(store);
		Assert.Contains(typeof(UnitOfWorkInterceptor),
			proxy.GetInterceptors().SelectMany(interceptor => interceptor.GetType().GetGenericArguments()));

		Guid[] years = [factory.SeededAcademicYearId];
		var rows = await store.GetBoardsAsync(years, CancellationToken.None);
		Assert.Contains(rows, row => row.Id == factory.SeededBoardId);
		using (currentTenant.Change(Guid.NewGuid()))
			Assert.Empty(await store.GetBoardsAsync(years, CancellationToken.None));
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
			store.GetBoardsAsync(years, new CancellationToken(canceled: true)));
	}

	[Fact]
	public async Task Year_picker_distinguishes_an_empty_school_from_an_unknown_year_and_rechecks_roles()
	{
		using var scope = Without();
		var school = Guid.NewGuid();
		var userId = Guid.NewGuid();
		using var tenant = scope.Resolve<ICurrentTenant>().Change(school);
		using var principal = SignIn(scope, userId, school);
		var role = new IdentityRole(Guid.NewGuid(), "admin", school);
		var user = new IdentityUser(userId, "scope-user", "scope-user@example.invalid", school);
		user.AddRole(role.Id);
		var units = scope.Resolve<IUnitOfWorkManager>();
		var contexts = scope.Resolve<IDbContextProvider<AuthenticationDbContext>>();
		using (var unit = units.Begin(requiresNew: true))
		{
			var db = await contexts.GetDbContextAsync();
			db.AddRange(role, user);
			await unit.CompleteAsync();
		}
		var service = scope.Resolve<IUserScopeAppService>();
		var picker = await service.GetUserScopeHierarchyAsync(userId, yearsOnly: true);
		Assert.True(picker.IsAdmin);
		Assert.Empty(picker.AccessibleHierarchy);
		var error = await Assert.ThrowsAsync<BusinessException>(() =>
			service.GetUserScopeHierarchyAsync(userId, factory.SeededAcademicYearId, yearsOnly: true));
		Assert.Equal(UserScopeErrorCodes.AcademicYearNotFound, error.Code);

		using (var unit = units.Begin(requiresNew: true))
		{
			var db = await contexts.GetDbContextAsync();
			var account = await db.Users.Include(item => item.Roles).SingleAsync(item => item.Id == userId);
			account.RemoveRole(role.Id);
			await unit.CompleteAsync();
		}
		Assert.False((await service.GetUserScopeHierarchyAsync(userId, yearsOnly: true)).IsAdmin);
	}

	[Fact]
	public async Task Year_picker_preserves_the_target_user_tenant_check()
	{
		using var scope = Without(typeof(EmployeeOrganizationAssignmentSyncer));
		using var tenant = scope.Resolve<ICurrentTenant>().Change(Guid.NewGuid());
		using var principal = SignIn(scope);
		var service = scope.Resolve<IUserScopeAppService>();
		await Assert.ThrowsAsync<EntityNotFoundException>(() => service.GetUserScopeHierarchyAsync(UserId, yearsOnly: true));
	}

	private static IDisposable SignIn(ILifetimeScope scope, Guid? user = null, Guid? school = null) =>
		scope.Resolve<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
		[
			new Claim(AbpClaimTypes.UserId, (user ?? UserId).ToString()),
			new Claim(AbpClaimTypes.TenantId, (school ?? TenantId).ToString())
		], TestAuthHandler.SchemeName)));

	private ILifetimeScope Without(params Type[] dependencies) =>
		factory.Services.GetRequiredService<ILifetimeScope>().BeginLifetimeScope(builder =>
		{
			foreach (var dependency in dependencies)
				builder.Register<object>(_ => throw new InvalidOperationException($"Unexpected dependency: {dependency}")).As(dependency);
		});
}
