using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Security.Permissions;

public partial class PermissionConsistencyApi_Tests
{
	[Fact]
	public async Task Yearless_stage_and_year_specific_role_do_not_combine_into_school_wide_access()
	{
		var (role, userId) = await CreateTargetAsync();
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var repository = services.GetRequiredService<IUserScopeResolutionRepository>();
		db.Add(new UserScopeAssignment(Guid.NewGuid(), school, userId: userId, educationMediumStageId: Factory.SeededMediumStageId));
		db.Add(new UserScopeAssignment(Guid.NewGuid(), school, roleName: role, academicYearId: Factory.SeededAcademicYearId));
		await db.SaveChangesAsync();
		(await repository.HasActiveTenantWideAssignmentAsync(userId)).ShouldBeFalse();

		db.Add(new UserScopeAssignment(Guid.NewGuid(), school, roleName: role));
		await db.SaveChangesAsync();
		using (var reads = new SelectCommandCapture("UserScopeAssignments", connection: db.Database.GetDbConnection()))
		{
			(await repository.HasActiveTenantWideAssignmentAsync(userId)).ShouldBeTrue();
			reads.Commands.Count.ShouldBe(1);
		}

		var user = await db.Set<IdentityUser>().Include(row => row.Roles).SingleAsync(row => row.Id == userId);
		user.Roles.Clear();
		await db.SaveChangesAsync();
		(await repository.HasActiveTenantWideAssignmentAsync(userId)).ShouldBeFalse();
		await unit.CompleteAsync();
	}

	[Fact]
	public async Task Direct_school_wide_access_requires_current_school_active_assignment_and_active_account()
	{
		var (_, userId) = await CreateTargetAsync();
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var current = services.GetRequiredService<ICurrentTenant>();
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = current.Change(school);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var repository = services.GetRequiredService<IUserScopeResolutionRepository>();
		var grant = new UserScopeAssignment(Guid.NewGuid(), school, userId: userId);
		db.Add(grant);
		await db.SaveChangesAsync();
		(await repository.HasActiveTenantWideAssignmentAsync(userId)).ShouldBeTrue();
		using (current.Change(Guid.NewGuid()))
			(await repository.HasActiveTenantWideAssignmentAsync(userId)).ShouldBeFalse();
		using (current.Change(null))
			(await repository.HasActiveTenantWideAssignmentAsync(userId)).ShouldBeFalse();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
			repository.HasActiveTenantWideAssignmentAsync(userId, new CancellationToken(canceled: true)));

		grant.Deactivate();
		await db.SaveChangesAsync();
		(await repository.HasActiveTenantWideAssignmentAsync(userId)).ShouldBeFalse();
		grant.Activate();
		await db.SaveChangesAsync();
		(await repository.HasActiveTenantWideAssignmentAsync(userId)).ShouldBeTrue();

		var user = await db.Set<IdentityUser>().SingleAsync(row => row.Id == userId);
		user.SetIsActive(false);
		await db.SaveChangesAsync();
		(await repository.HasActiveTenantWideAssignmentAsync(userId)).ShouldBeFalse();
		await unit.CompleteAsync();
	}
}
