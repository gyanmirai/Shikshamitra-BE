using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HostTenants;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Security.Permissions;

public partial class PermissionConsistencyApi_Tests
{
	private const string SessionUrl = "/api/host/session-context";
	private const string SessionWithGrants = SessionUrl + "?includePermissions=true";

	[Fact]
	public async Task Single_session_role_lookup_matches_the_batch_and_rechecks_school_and_membership()
	{
		var (school, user) = await CreateAdminTargetAsync();
		var (otherSchool, otherUser) = await CreateAdminTargetAsync();
		await CheckAsync(school, ["admin"]);
		await CheckAsync(otherSchool, null);
		await ChangeSessionUserAsync(school, user, (_, account) =>
		{
			account.Roles.Clear();
			return Task.CompletedTask;
		});
		await CheckAsync(school, []);
		await ChangeSessionUserAsync(school, user, (_, account) =>
		{
			account.SetIsActive(false);
			return Task.CompletedTask;
		});
		await CheckAsync(school, null);

		async Task CheckAsync(Guid tenantId, string[]? expectedRoles)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
			var repository = services.GetRequiredService<IUserScopeResolutionRepository>();
			var single = await repository.GetActiveRoleNamesByUserIdsAsync([user]);
			var batch = await repository.GetActiveRoleNamesByUserIdsAsync([user, otherUser]);
			single.ContainsKey(user).ShouldBe(expectedRoles != null);
			batch.ContainsKey(user).ShouldBe(single.ContainsKey(user));
			if (expectedRoles != null)
			{
				Assert.Equal(expectedRoles, single[user]);
				Assert.Equal(expectedRoles, batch[user]);
			}
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
				repository.GetActiveRoleNamesByUserIdsAsync([user], new CancellationToken(true)));
		}
	}

	[Fact]
	public async Task Admin_session_checks_the_non_role_permission_and_its_current_denial()
	{
		const string lookup = IdentityPermissions.UserLookup.Default;
		var (tenant, user) = await CreateAdminTargetAsync();
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenant.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, user.ToString());
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, lookup);

		var granted = await AssertSessionParityAsync(client, user);
		granted.Single(p => p.Name == lookup).ShouldBe(new SessionPermissionDto(lookup, true, false));
		await ChangeSessionUserAsync(tenant, user, async (services, _) =>
			await services.GetRequiredService<IUserPermissionDenyStore>().SetDeniedAsync(user, lookup, true));
		var denied = await AssertSessionParityAsync(client, user);
		denied.Single(p => p.Name == lookup).ShouldBe(new SessionPermissionDto(lookup, false, false));
		denied.Single(p => p.Name == View).ShouldBe(new SessionPermissionDto(View, true, true));
	}

	[Fact]
	public async Task Session_permissions_match_the_self_catalogue_and_recheck_admin_membership_and_denials()
	{
		var (tenant, user) = await CreateAdminTargetAsync();
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenant.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, user.ToString());
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, View);

		var original = await client.GetFromJsonAsync<JsonElement>(SessionUrl);
		original.TryGetProperty("permissions", out _).ShouldBeFalse();
		await ChangeSessionUserAsync(tenant, user, async (services, _) =>
			await services.GetRequiredService<IUserPermissionDenyStore>().SetDeniedAsync(user, View, true));
		var admin = await AssertSessionParityAsync(client, user);
		admin.Single(p => p.Name == View).ShouldBe(new SessionPermissionDto(View, true, true));
		admin.ShouldNotContain(p => p.Name == "AbpTenantManagement.Tenants.Create");

		// The test token still says admin. The next request must consult live membership.
		await ChangeSessionUserAsync(tenant, user, (_, identity) =>
		{
			identity.Roles.Clear();
			return Task.CompletedTask;
		});
		var revoked = await AssertSessionParityAsync(client, user);
		revoked.Single(p => p.Name == View).ShouldBe(new SessionPermissionDto(View, false, false));
		revoked.ShouldNotContain(p => p.GrantedByBuiltInAdmin);
		await ChangeSessionUserAsync(tenant, user, (services, _) =>
			services.GetRequiredService<IUserPermissionDenyStore>().SetDeniedAsync(user, View, false));
		var restored = await AssertSessionParityAsync(client, user);
		restored.Single(p => p.Name == View).ShouldBe(new SessionPermissionDto(View, true, false));
	}

	[Fact]
	public async Task Session_permissions_require_an_active_identity_in_the_authenticated_school()
	{
		using var anonymous = CreateAnonymousClient();
		(await anonymous.GetAsync(SessionWithGrants)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		var (tenant, user) = await CreateAdminTargetAsync();
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, user.ToString());
		(await client.GetAsync(SessionWithGrants)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		await ChangeSessionUserAsync(tenant, user, (_, identity) =>
		{
			identity.SetIsActive(false);
			return Task.CompletedTask;
		});
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenant.ToString());
		(await client.GetAsync(SessionWithGrants)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	private async Task ChangeSessionUserAsync(Guid tenantId, Guid userId, Func<IServiceProvider, IdentityUser, Task> change)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var users = services.GetRequiredService<IIdentityUserRepository>();
		var user = await users.GetAsync(userId);
		await change(services, user);
		await users.UpdateAsync(user);
		await uow.CompleteAsync();
	}

	private async Task<SessionPermissionDto[]> AssertSessionParityAsync(HttpClient client, Guid userId)
	{
		var full = await client.GetFromJsonAsync<GetPermissionListResultDto>(Url("U", userId.ToString()), JsonOptions);
		var context = await client.GetFromJsonAsync<HostSessionContextDto>(SessionWithGrants, JsonOptions);
		var grants = context!.Permissions!.ToArray();
		grants.ShouldNotBeEmpty();
		grants.ShouldBe(full!.Groups.SelectMany(group => group.Permissions).Select(p =>
			new SessionPermissionDto(p.Name, p.IsGranted, p.IsGranted && p.GrantedProviders.Any(source =>
				source.ProviderName == "R" && source.ProviderKey == "admin"))).ToArray());
		return grants;
	}
}