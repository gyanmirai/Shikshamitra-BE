using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OtpNet;
using ShikshaMitra.HostTenants;
using ShikshaMitra.Infrastructure.Auth;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Security;

[Collection(ApiTestCollection.Name)]
public class SchoolSupportApi_Tests(PrivilegedMfaFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<PrivilegedMfaFactory>
{
	private const string Route = "/api/security/support-access/";
	private static readonly Guid School = Guid.Parse(TestAuthHandler.TestTenantId);

	[Fact]
	public void Grant_expires_at_30_minutes_and_revocation_is_final()
	{
		var now = DateTime.UtcNow;
		var actor = Guid.NewGuid();
		var grant = new SchoolSupportGrant(Guid.NewGuid(), School, actor, Guid.NewGuid(), Guid.NewGuid(), now);
		Assert.False(grant.Allows(actor, now.AddTicks(-1)));
		Assert.True(grant.Allows(actor, now));
		Assert.False(grant.Allows(Guid.NewGuid(), now));
		Assert.True(grant.Allows(actor, now.AddMinutes(30).AddTicks(-1)));
		Assert.False(grant.Allows(actor, now.AddMinutes(30)));
		var revoker = Guid.NewGuid();
		grant.Revoke(revoker, now.AddMinutes(1));
		grant.Revoke(Guid.NewGuid(), now.AddMinutes(2));
		Assert.Equal(revoker, grant.RevokedBy);
		Assert.False(grant.Allows(actor, now.AddMinutes(3)));
	}

	[Fact]
	public async Task Only_named_host_can_read_approved_school_setup_until_revocation_or_expiry()
	{
		using var support = await SignInAsync(null, false);
		using var other = await SignInAsync(null, false);
		using var admin = await SignInAsync(School, true);
		using var staff = await SignInAsync(School, false);
		var caseId = Guid.NewGuid();
		const string contextUrl = "/api/host/session-context?includePermissions=true";
		var hostContext = await support.GetFromJsonAsync<HostSessionContextDto>(contextUrl);
		Assert.True(hostContext!.CanRequestSchoolDiagnostics);
		Assert.False(hostContext.CanManageSchoolDiagnostics);
		var schoolContext = await admin.GetFromJsonAsync<HostSessionContextDto>(contextUrl);
		Assert.True(schoolContext!.CanManageSchoolDiagnostics);
		Assert.False(schoolContext.CanRequestSchoolDiagnostics);
		Assert.False((await staff.GetFromJsonAsync<HostSessionContextDto>(contextUrl))!.CanManageSchoolDiagnostics);

		async Task<SupportApprovalInput> RequestAsync(Guid school)
		{
			using var result = await support.PostAsJsonAsync(Route + "request", new SupportRequestInput(school, caseId));
			result.EnsureSuccessStatusCode();
			Assert.True(result.Headers.CacheControl?.NoStore);
			var request = (await result.Content.ReadFromJsonAsync<SupportRequestDto>())!;
			return new() { CaseId = caseId, OperatorId = request.OperatorId, Ticket = request.Ticket };
		}

		var approval = await RequestAsync(School);
		var wrongSchool = await RequestAsync(Guid.NewGuid());
		var approve = Route + "approve";
		Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(approve, wrongSchool)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync(approve, approval)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync(approve, approval)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Route + "mine")).StatusCode);
		Assert.Empty((await support.GetFromJsonAsync<SupportGrantDto[]>(Route + "mine"))!);

		async Task<SupportGrantDto> ApproveAsync()
		{
			using var result = await admin.PostAsJsonAsync(approve, approval);
			result.EnsureSuccessStatusCode();
			return (await result.Content.ReadFromJsonAsync<SupportGrantDto>())!;
		}

		var grant = await ApproveAsync();
		Assert.Equal(grant.Id, (await ApproveAsync()).Id);
		Assert.Equal(TimeSpan.FromMinutes(30), grant.ExpiresAtUtc - grant.ApprovedAtUtc);
		Assert.Equal(grant.Id, Assert.Single((await support.GetFromJsonAsync<SupportGrantDto[]>(Route + "mine"))!).Id);
		Assert.Empty((await other.GetFromJsonAsync<SupportGrantDto[]>(Route + "mine"))!);
		var read = $"{Route}{grant.Id}/diagnostics";
		Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync(read, null)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync(read, null)).StatusCode);
		support.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "AbpTenantManagement.Tenants");
		Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync(read, null)).StatusCode);
		support.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);

		using var diagnostic = await support.PostAsync(read, null);
		diagnostic.EnsureSuccessStatusCode();
		Assert.True(diagnostic.Headers.CacheControl?.NoStore);
		var data = await diagnostic.Content.ReadFromJsonAsync<JsonElement>();
		Assert.Equal(new[] { "academicStructureReady", "expiresAtUtc", "setupCompleted" },
			data.EnumerateObject().Select(p => p.Name).Order().ToArray());
		var history = await admin.GetFromJsonAsync<SupportGrantDto[]>(Route + "school");
		Assert.Equal(1, Assert.Single(history!, row => row.Id == grant.Id).ReadCount);
		var revoke = $"{Route}{grant.Id}/revoke";
		Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync(revoke, null)).StatusCode);
		(await admin.PostAsync(revoke, null)).EnsureSuccessStatusCode();
		(await admin.PostAsync(revoke, null)).EnsureSuccessStatusCode();
		Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync(read, null)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(approve, approval)).StatusCode);

		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(null))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var expired = new SchoolSupportGrant(Guid.NewGuid(), School, approval.OperatorId, Guid.NewGuid(),
				Guid.NewGuid(), DateTime.UtcNow.AddMinutes(-31));
			await scope.ServiceProvider.GetRequiredService<IRepository<SchoolSupportGrant, Guid>>().InsertAsync(expired);
			await unit.CompleteAsync();
			read = $"{Route}{expired.Id}/diagnostics";
		}
		Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync(read, null)).StatusCode);
		Assert.Empty((await support.GetFromJsonAsync<SupportGrantDto[]>(Route + "mine"))!);
	}

	private async Task<HttpClient> SignInAsync(Guid? school, bool admin)
	{
		var id = Guid.NewGuid();
		var name = $"support-{id:N}";
		var password = $"New!9{id:N}";
		var clientId = $"support-app-{id:N}";
		Totp app;
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var services = scope.ServiceProvider;
			await services.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(new OpenIddictApplicationDescriptor
			{
				ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public,
				Permissions = { OpenIddictConstants.Permissions.Endpoints.Token, OpenIddictConstants.Permissions.GrantTypes.Password,
					OpenIddictConstants.Permissions.Scopes.Profile, OpenIddictConstants.Permissions.Scopes.Email,
					OpenIddictConstants.Permissions.Prefixes.Scope + "ShikshaMitra" }
			});
			var users = services.GetRequiredService<IdentityUserManager>();
			var account = new IdentityUser(id, name, name + "@example.invalid", school);
			account.SetEmailConfirmed(true);
			Assert.True((await users.CreateAsync(account, password)).Succeeded);
			if (admin)
			{
				var roles = services.GetRequiredService<IdentityRoleManager>();
				if (await roles.FindByNameAsync("admin") == null)
					Assert.True((await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "admin", school))).Succeeded);
				Assert.True((await users.AddToRoleAsync(account, "admin")).Succeeded);
			}
			Assert.True((await users.SetLockoutEnabledAsync(account, true)).Succeeded);
			Assert.True((await users.ResetAuthenticatorKeyAsync(account)).Succeeded);
			Assert.True((await users.SetTwoFactorEnabledAsync(account, true)).Succeeded);
			app = new Totp(Base32Encoding.ToBytes((await users.GetAuthenticatorKeyAsync(account))!));
			await unit.CompleteAsync();
		}
		using var login = CreateAnonymousClient();
		login.BaseAddress = new Uri("https://localhost");
		if (school.HasValue) login.DefaultRequestHeaders.Add("__tenant", school.Value.ToString());
		using var response = await login.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
		{
			["grant_type"] = "password", ["client_id"] = clientId, ["username"] = name,
			["password"] = password, ["scope"] = "openid profile email ShikshaMitra",
			["TwoFactorProvider"] = "Authenticator", ["TwoFactorCode"] = app.ComputeTotp()
		}));
		response.EnsureSuccessStatusCode();
		var result = await response.Content.ReadFromJsonAsync<JsonElement>();
		var api = Factory.CreateClient();
		api.BaseAddress = login.BaseAddress;
		if (school.HasValue) api.DefaultRequestHeaders.Add("__tenant", school.Value.ToString());
		api.DefaultRequestHeaders.Add("X-Test-Real-Bearer", "true");
		api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", result.GetProperty("access_token").GetString());
		return api;
	}
}
