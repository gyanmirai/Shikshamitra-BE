using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.OrganizationUnits;
using ShikshaMitra.Security.OrganizationUnits.Dtos;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Security;

public class OrganizationUnitAccessTestFactory : ShikshaMitraApiTestFactory
{
	protected override bool InitializeTestData => false;

	public async Task<(Guid TenantId, Guid AdminId, Guid StaffId, Guid UnitId)> SeedAsync()
	{
		using var scope = Services.CreateScope();
		var services = scope.ServiceProvider;
		var currentTenant = services.GetRequiredService<ICurrentTenant>();
		using var host = currentTenant.Change(null);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var tenant = await services.GetRequiredService<ITenantManager>().CreateAsync($"department-{Guid.NewGuid():N}");
		await services.GetRequiredService<IRepository<Tenant, Guid>>().InsertAsync(tenant);

		using var school = currentTenant.Change(tenant.Id);
		var adminRole = new IdentityRole(Guid.NewGuid(), "admin", tenant.Id);
		await services.GetRequiredService<IIdentityRoleRepository>().InsertAsync(adminRole);
		var staff = new IdentityUser(Guid.NewGuid(), "department-staff", "department-staff@example.invalid", tenant.Id);
		var admin = new IdentityUser(Guid.NewGuid(), "department-admin", "department-admin@example.invalid", tenant.Id);
		admin.AddRole(adminRole.Id);
		var users = services.GetRequiredService<IIdentityUserRepository>();
		await users.InsertAsync(staff);
		await users.InsertAsync(admin);

		var department = new OrganizationUnit(Guid.NewGuid(), "Academic Office", tenantId: tenant.Id);
		await services.GetRequiredService<OrganizationUnitManager>().CreateAsync(department);
		await unit.CompleteAsync();
		return (tenant.Id, admin.Id, staff.Id, department.Id);
	}
}

[Trait("Module", "Security"), Trait("Tier", "Critical")]
public class OrganizationUnitAccessApi_Tests(OrganizationUnitAccessTestFactory factory)
	: IClassFixture<OrganizationUnitAccessTestFactory>
{
	private const string Tree = "/api/organization-units/tree";

	[Fact]
	public async Task An_anonymous_caller_must_sign_in_before_reading_departments()
	{
		using var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Skip-Auth", "true");
		using var response = await client.GetAsync(Tree);
		response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	[Fact]
	public async Task Tenant_staff_and_host_callers_cannot_read_departments()
	{
		var data = await factory.SeedAsync();
		using var staff = Client(data.StaffId, data.TenantId);
		using var host = Client(data.AdminId, null);
		using var staffResponse = await staff.GetAsync(Tree);
		using var hostResponse = await host.GetAsync(Tree);
		staffResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		hostResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task A_persisted_tenant_administrator_only_reads_departments_in_that_tenant()
	{
		var school = await factory.SeedAsync();
		var otherSchool = await factory.SeedAsync();
		using var client = Client(school.AdminId, school.TenantId);
		using var response = await client.GetAsync(Tree);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var departments = await response.Content.ReadFromJsonAsync<TreeOutput[]>();
		departments.ShouldNotBeNull();
		departments.ShouldHaveSingleItem().Key.ShouldBe(school.UnitId);
		departments.ShouldNotContain(department => department.Key == otherSchool.UnitId);
	}

	[Fact]
	public async Task The_direct_application_service_requires_a_persisted_tenant_administrator()
	{
		var data = await factory.SeedAsync();
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(data.TenantId);
		using var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(
			new ClaimsPrincipal(new ClaimsIdentity(
				[
					new Claim(AbpClaimTypes.UserId, data.StaffId.ToString()),
					new Claim(AbpClaimTypes.TenantId, data.TenantId.ToString()),
				], TestAuthHandler.SchemeName)));
		var department = services.GetRequiredService<IOrganizationUnitAppService>();
		await Should.ThrowAsync<AbpAuthorizationException>(() => department.GetTreeAsync());
	}

	private HttpClient Client(Guid userId, Guid? tenantId)
	{
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, userId.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenantId?.ToString() ?? "host");
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "staff");
		return client;
	}
}
