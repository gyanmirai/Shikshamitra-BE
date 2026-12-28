using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR;

internal static class HrTestActors
{
	internal static async Task<Guid> SeedOtherSchoolAsync(this ShikshaMitraApiTestFactory factory)
	{
		// An unknown tenant stops at the host's HTML 404 before the HR action runs.
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var host = services.GetRequiredService<ICurrentTenant>().Change(null);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var school = await services.GetRequiredService<ITenantManager>().CreateAsync($"HR-{Guid.NewGuid():N}");
		await services.GetRequiredService<ITenantRepository>().InsertAsync(school);
		await unit.CompleteAsync();
		return school.Id;
	}

	internal static async Task<HttpClient> CreateOtherSchoolAdminAsync(this ShikshaMitraApiTestFactory factory)
	{
		var tenantId = await factory.SeedOtherSchoolAsync();
		var userId = await factory.SeedVerifiedAdminAsync(tenantId);
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenantId.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, userId.ToString());
		return client;
	}

	/// <summary>The year covering today. The default seeded year can already be over.</summary>
	internal static async Task<Guid> ReadCurrentAcademicYearIdAsync(this ShikshaMitraApiTestFactory factory)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var today = EmployeeTestHelper.SchoolToday.ToDateTime(TimeOnly.MinValue);
		return (await scope.ServiceProvider.GetRequiredService<IRepository<AcademicYear, Guid>>()
			.GetListAsync(year => year.StartDate <= today && year.EndDate >= today)).First().Id;
	}

	internal static Task<Guid> SeedVerifiedLeaveAdminAsync(this ShikshaMitraApiTestFactory factory)
		=> factory.SeedVerifiedAdminAsync(Guid.Parse(TestAuthHandler.TestTenantId));

	private static async Task<Guid> SeedVerifiedAdminAsync(this ShikshaMitraApiTestFactory factory, Guid tenantId)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var users = services.GetRequiredService<IdentityUserManager>();
		var roles = services.GetRequiredService<IdentityRoleManager>();
		var id = Guid.NewGuid();
		var user = new IdentityUser(id, $"hr-admin-{id:N}", $"hr-admin-{id:N}@example.test", tenantId);
		(await users.CreateAsync(user)).Succeeded.ShouldBeTrue();
		if (await roles.FindByNameAsync("admin") is null)
			(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "admin", tenantId))).Succeeded.ShouldBeTrue();
		(await users.AddToRoleAsync(user, "admin")).Succeeded.ShouldBeTrue();
		await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
			new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: id, description: "Synthetic school administrator"));
		await unit.CompleteAsync();
		return id;
	}
}
