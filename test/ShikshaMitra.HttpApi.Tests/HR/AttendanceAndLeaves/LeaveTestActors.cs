using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal static class LeaveTestActors
{
	internal static async Task<Guid> SeedVerifiedLeaveAdminAsync(this ShikshaMitraApiTestFactory factory)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var users = services.GetRequiredService<IdentityUserManager>();
		var roles = services.GetRequiredService<IdentityRoleManager>();
		var id = Guid.NewGuid();
		var user = new IdentityUser(id, $"leave-admin-{id:N}", $"leave-admin-{id:N}@example.test", tenantId);
		(await users.CreateAsync(user)).Succeeded.ShouldBeTrue();
		if (await roles.FindByNameAsync("admin") is null)
			(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "admin", tenantId))).Succeeded.ShouldBeTrue();
		(await users.AddToRoleAsync(user, "admin")).Succeeded.ShouldBeTrue();
		await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
			new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: id, description: "Synthetic leave administrator"));
		await unit.CompleteAsync();
		return id;
	}
}
