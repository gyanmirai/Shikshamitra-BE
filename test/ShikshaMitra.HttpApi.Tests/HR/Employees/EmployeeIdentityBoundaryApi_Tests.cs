using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Uow;
using Xunit;
using Staff = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList;

namespace ShikshaMitra.HR.Employees;

[Collection(ApiTestCollection.Name), TestModule(TestTraits.Modules.HR)]
public class EmployeeIdentityBoundaryApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private static readonly Guid School = Guid.Parse(TestAuthHandler.TestTenantId);

	[Theory, InlineData(true), InlineData(false), TestTier(TestTraits.Tiers.Critical)]
	public async Task Staff_access_projection_respects_the_live_school_and_soft_delete_filters(bool editor)
	{
		var staff = await EmployeeTestHelper.CreateEmployeeAsync(Client, "SalaryScope");
		async Task<bool> CheckAccessAsync(IServiceProvider services)
		{
			using var read = editor ? SalaryEditorRead.Begin(services.GetRequiredService<IUnitOfWorkManager>()) : null;
			var repository = services.GetRequiredService<IEmployeeRepository>();
			var current = await repository.GetAccessInfoAsync(staff.Id);
			current.TenantId.ShouldBe(School);
			current.UserId.ShouldBe(staff.UserId);
			using (services.GetRequiredService<ICurrentTenant>().Change(Guid.NewGuid()))
			{
				await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(
					() => repository.GetAccessInfoAsync(staff.Id));
			}
			if (read != null) await read.CompleteAsync();
			return true;
		}
		await InSchoolAsync(CheckAccessAsync);
		await InSchoolAsync(async services =>
		{
			await services.GetRequiredService<IEmployeeRepository>().DeleteAsync(staff.Id, autoSave: true);
			return true;
		});
		await InSchoolAsync(async services =>
		{
			using var read = editor ? SalaryEditorRead.Begin(services.GetRequiredService<IUnitOfWorkManager>()) : null;
			var repository = services.GetRequiredService<IEmployeeRepository>();
			await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(
				() => repository.GetAccessInfoAsync(staff.Id));
			if (read != null) await read.CompleteAsync();
			return true;
		});
	}

	[Theory, InlineData(true), InlineData(false), TestTier(TestTraits.Tiers.Critical)]
	public async Task Staff_role_changes_reject_self_and_undelegated_grants(bool self)
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LimitedEditor");
		var role = await NewRoleAsync(!self);
		using var editor = Limited(Staff.Edit, IdentityPermissions.Users.Update);
		if (self) editor.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, employee.UserId!.Value.ToString());
		var update = EmployeeTestHelper.BuildPersonalInfoRequest("LimitedEditor");
		update.Email = employee.Email;
		update.RoleId = role;
		using var result = await editor.PutAsJsonAsync($"/api/employees/{employee.Id}/personal-info", update, JsonOptions);
		result.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		await InSchoolAsync(async services =>
		{
			var user = await services.GetRequiredService<IdentityUserManager>().GetByIdAsync(employee.UserId!.Value);
			user.Roles.ShouldContain(x => x.RoleId == employee.RoleId);
			user.Roles.ShouldNotContain(x => x.RoleId == role);
			return true;
		});
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Restricted_role_is_hidden_and_rejected_on_creation()
	{
		var role = await NewRoleAsync(true);
		using var editor = Limited(Staff.Add);
		var request = EmployeeTestHelper.BuildPersonalInfoRequest("BoundedRole");
		request.RoleId = role;
		using var content = new MultipartFormDataContent();
		content.Add(new StringContent(JsonSerializer.Serialize(request, JsonOptions)), "data");
		using var result = await editor.PostAsync("/api/employees/personal-info", content);
		result.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var roles = await editor.GetFromJsonAsync<ListResultDto<EmployeeAssignableRoleDto>>("/api/employees/assignable-roles", JsonOptions);
		roles!.Items.ShouldNotContain(x => x.Id == role);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Staff_cannot_replace_their_own_scope_with_bulk_assign()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LimitedScope");
		using var editor = Limited(Staff.Edit, "ShikshaMitra.UserScope.BulkAssign");
		editor.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, employee.UserId!.Value.ToString());
		var request = new { userIds = new[] { employee.UserId.Value }, academicYearId = Factory.SeededAcademicYearId,
			scopes = new[] { new { educationBoardId = Factory.SeededBoardId } } };
		using var result = await editor.PutAsJsonAsync($"/api/employees/{employee.Id}/academic-permission", request, JsonOptions);
		result.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var direct = await editor.PostAsJsonAsync("/api/app/user-scope/bulk-assign", request, JsonOptions);
		direct.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Theory, InlineData(2), InlineData(3), TestTier(TestTraits.Tiers.Critical)]
	public async Task Exit_closes_the_account_and_cannot_be_undone_via_inactive(int status)
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "ExitAccount");
		var id = employee.UserId!.Value;
		var (stamp, tokenId) = await InSchoolAsync(async services =>
		{
			var user = await services.GetRequiredService<IdentityUserManager>().GetByIdAsync(id);
			user.IsActive.ShouldBeTrue();
			var tokens = services.GetRequiredService<IOpenIddictTokenManager>();
			var token = await tokens.CreateAsync(new OpenIddictTokenDescriptor
			{
				Subject = id.ToString(), Status = OpenIddictConstants.Statuses.Valid, Type = OpenIddictConstants.TokenTypeHints.RefreshToken
			});
			return (user.SecurityStamp, (await tokens.GetIdAsync(token))!);
		});
		var url = $"/api/employees/{employee.Id}/status";
		var exit = new { employeeStatusType = status, remarks = "Synthetic exit", effectiveDate = EmployeeTestHelper.SchoolToday };
		using var saved = await Client.PutAsJsonAsync(url, exit, JsonOptions);
		saved.StatusCode.ShouldBe(HttpStatusCode.OK);
		await InSchoolAsync(async services =>
		{
			var user = await services.GetRequiredService<IdentityUserManager>().GetByIdAsync(id);
			user.IsActive.ShouldBeFalse();
			user.SecurityStamp.ShouldNotBe(stamp);
			var tokens = services.GetRequiredService<IOpenIddictTokenManager>();
			(await tokens.GetStatusAsync((await tokens.FindByIdAsync(tokenId))!)).ShouldBe(OpenIddictConstants.Statuses.Revoked);
			(await services.GetRequiredService<IUserScopeAssignmentRepository>().AnyAsync(x => x.UserId == id && x.IsActive)).ShouldBeFalse();
			return true;
		});
		using var former = Limited(Staff.Add);
		former.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, id.ToString());
		using var stale = await former.GetAsync("/api/employees/assignable-roles");
		stale.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

		using var retry = await Client.PutAsJsonAsync(url, exit, JsonOptions);
		retry.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var reopen = await Client.PutAsJsonAsync(url, exit with { employeeStatusType = 1 }, JsonOptions);
		reopen.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Theory, InlineData("012345678901"), InlineData("123456789012"), TestTier(TestTraits.Tiers.Critical)]
	public async Task Aadhaar_rejects_reserved_prefixes_on_creation_and_update(string value)
	{
		var request = EmployeeTestHelper.BuildPersonalInfoRequest("ReservedPrefix");
		request.AdharNo = value;
		using var content = new MultipartFormDataContent();
		content.Add(new StringContent(JsonSerializer.Serialize(request, JsonOptions)), "data");
		using var result = await Client.PostAsync("/api/employees/personal-info", content);
		result.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "AadhaarEdit");
		request.Email = employee.Email;
		using var update = await Client.PutAsJsonAsync($"/api/employees/{employee.Id}/personal-info", request, JsonOptions);
		update.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Changing_an_eligible_role_requires_identity_permission_even_when_editing_others()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "RoleChange");
		var update = EmployeeTestHelper.BuildPersonalInfoRequest("RoleChange");
		update.Email = employee.Email;
		update.RoleId = await NewRoleAsync(false);
		var url = $"/api/employees/{employee.Id}/personal-info";
		using var eligible = await Client.PutAsJsonAsync(url, update, JsonOptions);
		eligible.StatusCode.ShouldBe(HttpStatusCode.OK);
		update.RoleId = await NewRoleAsync(false);
		using var editor = Limited(Staff.Edit);
		using var rejected = await editor.PutAsJsonAsync(url, update, JsonOptions);
		rejected.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var manager = Limited(Staff.Edit, IdentityPermissions.Users.Update);
		using var saved = await manager.PutAsJsonAsync(url, update, JsonOptions);
		saved.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Deleted_tenant_account_cannot_continue_with_an_existing_session()
	{
		var id = Guid.NewGuid();
		var name = $"retired-{id:N}";
		await InSchoolAsync(async services =>
		{
			await services.GetRequiredService<IIdentityUserRepository>()
				.InsertAsync(new IdentityUser(id, name, name + "@example.invalid", School));
			return true;
		});
		using var client = Limited(Staff.Add);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, id.ToString());
		using var active = await client.GetAsync("/api/employees/assignable-roles");
		active.StatusCode.ShouldBe(HttpStatusCode.OK);
		await InSchoolAsync(async services =>
		{
			var users = services.GetRequiredService<IIdentityUserRepository>();
			await users.DeleteAsync(await users.GetAsync(id));
			return true;
		});
		using var stale = await client.GetAsync("/api/employees/assignable-roles");
		stale.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	private HttpClient Limited(params string[] permissions)
	{
		var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, string.Join(",", permissions));
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "HR Manager");
		return client;
	}

	private Task<Guid> NewRoleAsync(bool restricted) => InSchoolAsync(async services =>
	{
		var role = new IdentityRole(Guid.NewGuid(), $"Synthetic staff {Guid.NewGuid():N}", School);
		role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
		role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, EmployeeGroupAudience.Teaching);
		role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
		await services.GetRequiredService<IIdentityRoleRepository>().InsertAsync(role);
		if (restricted) await services.GetRequiredService<IRepository<PermissionGrant, Guid>>().InsertAsync(
			new PermissionGrant(Guid.NewGuid(), IdentityPermissions.Roles.ManagePermissions, "R", role.Name, School));
		return role.Id;
	});

	private async Task<T> InSchoolAsync<T>(Func<IServiceProvider, Task<T>> action)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(School);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var result = await action(scope.ServiceProvider);
		await unit.CompleteAsync();
		return result;
	}
}
