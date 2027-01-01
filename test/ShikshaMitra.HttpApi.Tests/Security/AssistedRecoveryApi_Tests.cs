using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using OpenIddict.Abstractions;
using OtpNet;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.Authenticator;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Security;

[Collection(ApiTestCollection.Name)]
public class AssistedRecoveryApi_Tests(PrivilegedMfaFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<PrivilegedMfaFactory>
{
	private const string Route = "/api/security/assisted-recovery/";
	private static readonly Guid School = Guid.Parse(TestAuthHandler.TestTenantId);

	private sealed record Account(Guid Id, string Name, string Password, Totp App, string Backup, string PreviousKey);

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Suspended_owner_needs_two_admins_mail_password_and_new_factor_and_remains_suspended(bool platform)
	{
		Guid? schoolId = platform ? null : School;
		var clientId = $"recovery-{Guid.NewGuid():N}";
		var caseId = Guid.NewGuid();
		Account maker, checker, owner, staff;
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(schoolId))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var services = scope.ServiceProvider;
			await services.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(new OpenIddictApplicationDescriptor
			{
				ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public,
				Permissions = { OpenIddictConstants.Permissions.Endpoints.Token,
					OpenIddictConstants.Permissions.GrantTypes.Password, OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
					OpenIddictConstants.Permissions.Scopes.Profile, OpenIddictConstants.Permissions.Scopes.Email,
					OpenIddictConstants.Permissions.Prefixes.Scope + "ShikshaMitra" }
			});
			var roles = services.GetRequiredService<IdentityRoleManager>();
			if (await roles.FindByNameAsync("admin") == null)
				Assert.True((await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "admin", schoolId))).Succeeded);

			var users = services.GetRequiredService<IdentityUserManager>();
			async Task<Account> CreateAsync(bool admin, bool active)
			{
				var id = Guid.NewGuid();
				var name = $"owner-{id:N}";
				var password = $"New!9{id:N}";
				var user = new IdentityUser(id, name, name + "@example.invalid", schoolId);
				user.SetEmailConfirmed(true);
				Assert.True((await users.CreateAsync(user, password)).Succeeded);
				if (admin) Assert.True((await users.AddToRoleAsync(user, "admin")).Succeeded);
				Assert.True((await users.SetLockoutEnabledAsync(user, true)).Succeeded);
				Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
				Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
				var backup = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
				user.SetIsActive(active);
				Assert.True((await users.UpdateAsync(user)).Succeeded);
				var key = (await users.GetAuthenticatorKeyAsync(user))!;
				return new(id, name, password, new Totp(Base32Encoding.ToBytes(key)), backup, key);
			}

			maker = await CreateAsync(true, true);
			checker = await CreateAsync(true, true);
			staff = await CreateAsync(false, true);
			owner = await CreateAsync(true, true);
			await unit.CompleteAsync();
		}

		using var login = CreateAnonymousClient();
		login.BaseAddress = new Uri("https://localhost");
		if (!platform) login.DefaultRequestHeaders.Add("__tenant", School.ToString());
		async Task<HttpClient> LoginAsync(Account account)
		{
			using var response = await login.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
			{
				["grant_type"] = "password", ["client_id"] = clientId, ["username"] = account.Name,
				["password"] = account.Password, ["scope"] = "openid profile email offline_access ShikshaMitra",
				["TwoFactorProvider"] = "Authenticator", ["TwoFactorCode"] = account.App.ComputeTotp()
			}));
			response.EnsureSuccessStatusCode();
			var result = await response.Content.ReadFromJsonAsync<JsonElement>();
			var api = Factory.CreateClient();
			api.BaseAddress = login.BaseAddress;
			if (!platform) api.DefaultRequestHeaders.Add("__tenant", School.ToString());
			api.DefaultRequestHeaders.Add("X-Test-Real-Bearer", "true");
			api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", result.GetProperty("access_token").GetString());
			return api;
		}

		using var first = await LoginAsync(maker);
		using var second = await LoginAsync(checker);
		using var ordinary = await LoginAsync(staff);
		using var oldSession = await LoginAsync(owner);
		async Task<bool> CanRecoverHostAsync(HttpClient client)
		{
			var context = await client.GetFromJsonAsync<JsonElement>("/api/host/session-context");
			return context.GetProperty("canRecoverHostAccounts").GetBoolean();
		}

		Assert.Equal(platform, await CanRecoverHostAsync(first));
		Assert.False(await CanRecoverHostAsync(ordinary));
		if (platform)
		{
			first.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "AbpTenantManagement.Tenants");
			Assert.False(await CanRecoverHostAsync(first));
			first.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		}
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(schoolId))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var accounts = scope.ServiceProvider.GetRequiredService<IdentityUserManager>();
			var account = (await accounts.FindByIdAsync(owner.Id.ToString()))!;
			account.SetIsActive(false);
			Assert.True((await accounts.UpdateAsync(account)).Succeeded);
			await unit.CompleteAsync();
		}

		async Task<string?> RequestAsync(HttpClient api, Account actor, Guid userId)
		{
			using var response = await api.PostAsJsonAsync(Route + "request", new { userId, caseId, twoFactorCode = actor.App.ComputeTotp() });
			response.EnsureSuccessStatusCode();
			return (await response.Content.ReadFromJsonAsync<RecoveryReviewDto>())!.Ticket;
		}
		async Task<bool> DecideAsync(HttpClient api, Account actor, string? ticket, bool approve, Guid reference)
		{
			using var response = await api.PostAsJsonAsync(Route + "decide", new
			{
				userId = owner.Id, caseId = reference, twoFactorCode = actor.App.ComputeTotp(), ticket, approve
			});
			response.EnsureSuccessStatusCode();
			return await response.Content.ReadFromJsonAsync<bool>();
		}

		Assert.Null(await RequestAsync(ordinary, staff, owner.Id));
		Assert.Null(await RequestAsync(first, maker, checker.Id));
		var denied = await RequestAsync(first, maker, owner.Id);
		Assert.NotNull(denied);
		Assert.False(await DecideAsync(first, maker, denied, true, caseId));
		Assert.False(await DecideAsync(second, checker, denied, true, Guid.NewGuid()));
		Assert.True(await DecideAsync(second, checker, denied, false, caseId));
		Assert.False(await DecideAsync(second, checker, denied, true, caseId));
		var approved = await RequestAsync(first, maker, owner.Id);
		Assert.NotNull(approved);
		Assert.True(await DecideAsync(second, checker, approved, true, caseId));
		Assert.False(await DecideAsync(second, checker, approved, true, caseId));
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(schoolId))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var identity = scope.ServiceProvider.GetRequiredService<IdentityUserManager>();
			var pending = (await identity.FindByIdAsync(owner.Id.ToString()))!;
			Assert.False(pending.IsActive);
			Assert.True(pending.TwoFactorEnabled);
			Assert.False(string.Equals(owner.PreviousKey, await identity.GetAuthenticatorKeyAsync(pending), StringComparison.Ordinal));
			Assert.False((await identity.RedeemTwoFactorRecoveryCodeAsync(pending, owner.Backup)).Succeeded);
			var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
			var revoked = 0;
			await foreach (var token in tokens.FindBySubjectAsync(owner.Id.ToString()))
			{
				Assert.NotEqual(OpenIddictConstants.Statuses.Valid, await tokens.GetStatusAsync(token));
				if (await tokens.GetStatusAsync(token) == OpenIddictConstants.Statuses.Revoked) revoked++;
			}
			Assert.True(revoked > 0);
			await unit.CompleteAsync();
		}

		var sent = factory.Mail.ReceivedCalls().Single(call => call.GetMethodInfo().Name == "SendAsync" &&
			Equals(call.GetArguments()[0], owner.Name + "@example.invalid"));
		var ticket = ((string)sent.GetArguments()[2]!).Split('\n').Last();
		async Task<AuthenticatorSetupDto> BeginAsync(HttpClient client, string value, string password)
		{
			using var response = await client.PostAsJsonAsync(Route + "begin", new { ticket = value, password });
			response.EnsureSuccessStatusCode();
			Assert.True(response.Headers.CacheControl?.NoStore);
			return (await response.Content.ReadFromJsonAsync<AuthenticatorSetupDto>())!;
		}

		using var otherWorkspace = CreateAnonymousClient();
		otherWorkspace.BaseAddress = login.BaseAddress;
		if (platform) otherWorkspace.DefaultRequestHeaders.Add("__tenant", School.ToString());
		Assert.Null((await BeginAsync(otherWorkspace, ticket, owner.Password)).Ticket);
		Assert.Null((await BeginAsync(login, approved, owner.Password)).Ticket);
		Assert.Null((await BeginAsync(login, ticket, "wrong-password")).Ticket);
		var setup = await BeginAsync(login, ticket, owner.Password);
		Assert.NotNull(setup.SetupKey);
		Assert.Null((await BeginAsync(login, ticket, owner.Password)).Ticket);
		var next = new Totp(Base32Encoding.ToBytes(setup.SetupKey));
		async Task<string[]> ConfirmAsync(string code)
		{
			using var response = await login.PostAsJsonAsync(Route + "confirm", new { setup.Ticket, code });
			response.EnsureSuccessStatusCode();
			Assert.True(response.Headers.CacheControl?.NoStore);
			return (await response.Content.ReadFromJsonAsync<AuthenticatorConfirmationDto>())!.RecoveryCodes;
		}

		var invalid = Enumerable.Range(0, 12).Select(i => i.ToString("D6"))
			.First(c => !next.VerifyTotp(c, out _, new VerificationWindow(4, 4)));
		Assert.Empty(await ConfirmAsync(invalid));
		var codes = await ConfirmAsync(next.ComputeTotp());
		Assert.Equal(10, codes.Length);
		Assert.Empty(await ConfirmAsync(next.ComputeTotp()));
		using var read = Factory.Services.CreateScope();
		using var tenant = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(schoolId);
		using var check = read.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var manager = read.ServiceProvider.GetRequiredService<IdentityUserManager>();
		var recovered = (await manager.FindByIdAsync(owner.Id.ToString()))!;
		Assert.False(recovered.IsActive);
		Assert.True(recovered.TwoFactorEnabled);
		Assert.Equal(10, await manager.CountRecoveryCodesAsync(recovered));
		Assert.False((await manager.RedeemTwoFactorRecoveryCodeAsync(recovered, owner.Backup)).Succeeded);
		Assert.True(await manager.VerifyTwoFactorTokenAsync(recovered, "Authenticator", next.ComputeTotp()));
		Assert.False(string.Equals(owner.PreviousKey, await manager.GetAuthenticatorKeyAsync(recovered), StringComparison.Ordinal));
		recovered.SetIsActive(true);
		Assert.True((await manager.UpdateAsync(recovered)).Succeeded);
		await check.CompleteAsync();
		using var expired = await oldSession.GetAsync("/api/host/session-context");
		Assert.Equal(System.Net.HttpStatusCode.Unauthorized, expired.StatusCode);
		using var fresh = await LoginAsync(owner with { App = next });
		using var context = await fresh.GetAsync("/api/host/session-context");
		context.EnsureSuccessStatusCode();
	}
}
