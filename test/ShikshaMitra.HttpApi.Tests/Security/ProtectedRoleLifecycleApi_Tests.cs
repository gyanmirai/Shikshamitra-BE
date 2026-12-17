using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.Roles;
using Shouldly;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.Security;

[Trait("Module", "Security"), Trait("Tier", "Critical")]
public class ProtectedRoleLifecycleApi_Tests(RoleDeletionTestFactory factory) : IClassFixture<RoleDeletionTestFactory>
{
	private const string Url = "/api/identity/roles";

	[Fact]
	public async Task Custom_roles_cannot_be_created_or_renamed_with_the_reserved_administrator_name()
	{
		var data = await factory.SeedAsync();
		using var client = Client(data.TenantId);
		await AssertBusinessErrorAsync(await client.PostAsJsonAsync(Url, RoleInput("ADMIN")),
			RoleErrorCodes.ProtectedAdministratorRole);

		var path = Url + "/" + data.RoleId;
		var original = (await client.GetFromJsonAsync<IdentityRoleDto>(path))!;
		await AssertBusinessErrorAsync(await client.PutAsJsonAsync(path, RoleInput("Admin", original.ConcurrencyStamp)),
			RoleErrorCodes.ProtectedAdministratorRole);
		(await client.GetFromJsonAsync<IdentityRoleDto>(path))!.Name.ShouldBe(original.Name);
	}

	[Fact]
	public async Task Old_nonstatic_administrator_role_allows_presentation_edits_but_cannot_be_renamed_deleted_or_made_default()
	{
		var data = await factory.SeedAsync(roleName: "admin");
		using var client = Client(data.TenantId);
		var path = Url + "/" + data.RoleId;
		var original = (await client.GetFromJsonAsync<IdentityRoleDto>(path))!;
		original.IsStatic.ShouldBeFalse();
		await AssertBusinessErrorAsync(await client.PutAsJsonAsync(path, RoleInput("Administrator", original.ConcurrencyStamp)),
			RoleErrorCodes.ProtectedAdministratorRole);
		await AssertBusinessErrorAsync(await client.DeleteAsync(path), RoleErrorCodes.ProtectedAdministratorRole);
		await AssertBusinessErrorAsync(await client.PutAsJsonAsync(path, RoleInput(original.Name, original.ConcurrencyStamp, isDefault: true)),
			RoleErrorCodes.AdministratorRoleCannotBeDefault);

		using var presentationUpdate = await client.PutAsJsonAsync(path,
			RoleInput(original.Name, original.ConcurrencyStamp, isPublic: !original.IsPublic));
		presentationUpdate.StatusCode.ShouldBe(HttpStatusCode.OK, await presentationUpdate.Content.ReadAsStringAsync());
		var persisted = (await client.GetFromJsonAsync<IdentityRoleDto>(path))!;
		persisted.Name.ShouldBe(original.Name);
		persisted.IsDefault.ShouldBeFalse();
		persisted.IsPublic.ShouldBe(!original.IsPublic);
	}

	[Fact]
	public async Task Existing_administrator_registration_default_can_be_removed()
	{
		var data = await factory.SeedAsync(roleName: "admin", isDefault: true);
		using var client = Client(data.TenantId);
		var path = Url + "/" + data.RoleId;
		var original = (await client.GetFromJsonAsync<IdentityRoleDto>(path))!;
		using var response = await client.PutAsJsonAsync(path,
			RoleInput(original.Name, original.ConcurrencyStamp, isPublic: original.IsPublic));
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		(await client.GetFromJsonAsync<IdentityRoleDto>(path))!.IsDefault.ShouldBeFalse();
	}

	[Fact]
	public async Task Ordinary_role_create_and_rename_remain_available_with_the_required_actions()
	{
		var data = await factory.SeedAsync();
		using var client = Client(data.TenantId);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, IdentityPermissions.Roles.Default);
		using var denied = await client.PostAsJsonAsync(Url, RoleInput("QA Reader"));
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await denied.Content.ReadAsStringAsync());
		client.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);

		using var creation = await client.PostAsJsonAsync(Url, RoleInput("QA Reader", isPublic: true));
		creation.IsSuccessStatusCode.ShouldBeTrue(await creation.Content.ReadAsStringAsync());
		var created = (await creation.Content.ReadFromJsonAsync<IdentityRoleDto>())!;
		var path = Url + "/" + created.Id;
		using var update = await client.PutAsJsonAsync(path,
			RoleInput("QA Reviewer", created.ConcurrencyStamp, isPublic: created.IsPublic));
		update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
		(await client.GetFromJsonAsync<IdentityRoleDto>(path))!.Name.ShouldBe("QA Reviewer");
	}

	private static object RoleInput(string name, string? concurrencyStamp = null, bool isDefault = false, bool isPublic = false) =>
		new
		{
			name, concurrencyStamp, isDefault, isPublic,
			employeeOnboardingAssignable = false,
			extraProperties = new
			{
				color = "#008967", roleAudience = "Employee", employeeGroupAudience = "Both", employeeOnboardingAssignable = false
			}
		};

	private HttpClient Client(Guid tenantId)
	{
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenantId.ToString());
		return client;
	}

	private static async Task AssertBusinessErrorAsync(HttpResponseMessage response, string code)
	{
		using (response)
		{
			var body = await response.Content.ReadAsStringAsync();
			response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
			using var problem = JsonDocument.Parse(body);
			problem.RootElement.GetProperty("errorCode").GetString().ShouldBe(code, body);
		}
	}
}
