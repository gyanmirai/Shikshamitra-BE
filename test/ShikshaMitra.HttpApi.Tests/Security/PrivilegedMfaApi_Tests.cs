using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Volo.Abp.Emailing;
using OpenIddict.Abstractions;
using OtpNet;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Security.Authenticator;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Security;

public sealed class PrivilegedMfaFactory : ShikshaMitraApiTestFactory
{
	public IEmailSender Mail { get; } = Substitute.For<IEmailSender>();

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureTestServices(services => services.AddSingleton(Mail));
	}

	protected override bool RequirePrivilegedMfa => true;
	protected override bool IncludeHrFixtures => false;
}

[Collection(ApiTestCollection.Name)]
public class PrivilegedMfaApi_Tests(PrivilegedMfaFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<PrivilegedMfaFactory>
{
	private const string Context = "/api/host/session-context";
	private const string Setup = "/api/security/me/authenticator/";
	private static readonly Guid School = Guid.Parse(TestAuthHandler.TestTenantId);

	[Theory]
	[InlineData("host")]
	[InlineData("role")]
	[InlineData("direct")]
	[InlineData("custom")]
	[InlineData("ordinary")]
	public async Task Only_current_database_privileges_require_setup(string kind)
	{
		Guid? tenant = kind == "host" ? null : School;
		var id = Guid.NewGuid();
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var user = new IdentityUser(id, $"staff-{id:N}", $"{id:N}@example.invalid", tenant);
			db.Add(user);
			if (kind is "role" or "custom")
			{
				var role = new IdentityRole(Guid.NewGuid(), kind == "role" ? "HR Manager" : $"custom-{id:N}", tenant);
				db.Add(role);
				user.AddRole(role.Id);
				if (kind == "custom")
					db.Add(new PermissionGrant(Guid.NewGuid(), "Finance.Revenue.View", "R", role.Name, tenant));
			}
			if (kind == "direct")
				db.Add(new PermissionGrant(Guid.NewGuid(), "HR.Payroll.View", "U", id.ToString(), tenant));
			await unit.CompleteAsync();
		}

		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, id.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenant?.ToString() ?? "host");
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, kind == "ordinary" ? "admin" : "Staff");
		using var response = await client.GetAsync(Context);
		Assert.Equal(kind == "ordinary" ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
		if (kind != "ordinary")
			Assert.Equal("MFA_ENROLLMENT_REQUIRED", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString());
	}

	[Fact]
	public async Task Pausing_authenticator_login_preserves_enrollment_and_reactivation_requires_proof()
	{
		const string setting = "Security:PauseAuthenticatorLogin";
		var configuration = Factory.Services.GetRequiredService<IConfiguration>();
		var previousSetting = configuration[setting];
		var enrolledId = Guid.NewGuid();
		var unenrolledId = Guid.NewGuid();
		var password = $"New!9{Guid.NewGuid():N}";
		var clientId = $"pause-{enrolledId:N}";
		string key;
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(School))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var users = scope.ServiceProvider.GetRequiredService<IdentityUserManager>();
			var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			foreach (var id in new[] { enrolledId, unenrolledId })
			{
				var user = new IdentityUser(id, $"pause-{id:N}", $"{id:N}@example.invalid", School);
				user.SetEmailConfirmed(true);
				Assert.True((await users.CreateAsync(user, password)).Succeeded);
				db.Add(new PermissionGrant(Guid.NewGuid(), "HR.Payroll.View", "U", id.ToString(), School));
				if (id == enrolledId)
				{
					Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
					Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
					Assert.Single((await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!);
				}
			}
			key = (await users.GetAuthenticatorKeyAsync(await users.GetByIdAsync(enrolledId)))!;
			await scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(new OpenIddictApplicationDescriptor
			{
				ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public,
				Permissions = { OpenIddictConstants.Permissions.Endpoints.Token,
					OpenIddictConstants.Permissions.GrantTypes.Password, OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
					OpenIddictConstants.Permissions.Scopes.Profile, OpenIddictConstants.Permissions.Scopes.Email,
					OpenIddictConstants.Permissions.Prefixes.Scope + "ShikshaMitra" }
			});
			await unit.CompleteAsync();
		}

		using var login = CreateAnonymousClient();
		login.BaseAddress = new Uri("https://localhost");
		login.DefaultRequestHeaders.Add("__tenant", School.ToString());
		using var api = Factory.CreateClient();
		api.BaseAddress = login.BaseAddress;
		api.DefaultRequestHeaders.Add("__tenant", School.ToString());
		api.DefaultRequestHeaders.Add("X-Test-Real-Bearer", "true");
		try
		{
			configuration[setting] = "false";
			var challenge = await ExchangeAsync(Credentials(enrolledId), HttpStatusCode.BadRequest);
			Assert.Equal("RequiresTwoFactor", challenge.GetProperty("error_description").GetString());
			var unenrolled = await ExchangeAsync(Credentials(unenrolledId), HttpStatusCode.OK);
			await ExpectContextAsync(unenrolled, HttpStatusCode.Forbidden);

			configuration[setting] = "true";
			await ExpectContextAsync(unenrolled, HttpStatusCode.OK);
			var wrong = Credentials(enrolledId);
			wrong["password"] = "incorrect";
			await ExchangeAsync(wrong, HttpStatusCode.BadRequest);
			var passwordOnly = await ExchangeAsync(Credentials(enrolledId), HttpStatusCode.OK);
			await ExpectContextAsync(passwordOnly, HttpStatusCode.OK);
			using (var support = await api.PostAsJsonAsync("/api/security/support-access/request", new { schoolId = School, caseId = Guid.NewGuid() }))
				Assert.Equal(HttpStatusCode.Unauthorized, support.StatusCode);
			var refreshed = await ExchangeAsync(Refresh(passwordOnly), HttpStatusCode.OK);
			await ExpectContextAsync(refreshed, HttpStatusCode.OK);
			var withCode = Credentials(enrolledId);
			withCode["TwoFactorProvider"] = "Authenticator";
			withCode["TwoFactorCode"] = "invalid";
			await ExchangeAsync(withCode, HttpStatusCode.BadRequest);
			withCode["TwoFactorCode"] = new Totp(Base32Encoding.ToBytes(key)).ComputeTotp();
			var verified = await ExchangeAsync(withCode, HttpStatusCode.OK);

			configuration[setting] = "false";
			await ExpectContextAsync(refreshed, HttpStatusCode.Unauthorized);
			await ExchangeAsync(Refresh(refreshed), HttpStatusCode.BadRequest);
			await ExpectContextAsync(unenrolled, HttpStatusCode.Forbidden);
			await ExpectContextAsync(verified, HttpStatusCode.OK);
			await ExchangeAsync(Refresh(verified), HttpStatusCode.OK);
			await ExchangeAsync(Credentials(enrolledId), HttpStatusCode.BadRequest);

			using var scope = Factory.Services.CreateScope();
			using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(School);
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var users = scope.ServiceProvider.GetRequiredService<IdentityUserManager>();
			var user = await users.GetByIdAsync(enrolledId);
			Assert.True(await users.GetTwoFactorEnabledAsync(user));
			Assert.Equal(key, await users.GetAuthenticatorKeyAsync(user));
			Assert.Equal(1, await users.CountRecoveryCodesAsync(user));
			await unit.CompleteAsync();
		}
		finally
		{
			configuration[setting] = previousSetting;
		}

		Dictionary<string, string> Credentials(Guid id) => new()
		{
			["grant_type"] = "password", ["client_id"] = clientId, ["username"] = $"pause-{id:N}",
			["password"] = password, ["scope"] = "openid profile email offline_access ShikshaMitra"
		};

		Dictionary<string, string> Refresh(JsonElement grant) => new()
		{
			["grant_type"] = "refresh_token", ["client_id"] = clientId,
			["refresh_token"] = grant.GetProperty("refresh_token").GetString()!
		};

		async Task<JsonElement> ExchangeAsync(Dictionary<string, string> grant, HttpStatusCode expected)
		{
			using var response = await login.PostAsync("/connect/token", new FormUrlEncodedContent(grant));
			Assert.Equal(expected, response.StatusCode);
			return await response.Content.ReadFromJsonAsync<JsonElement>();
		}

		async Task ExpectContextAsync(JsonElement grant, HttpStatusCode expected)
		{
			api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", grant.GetProperty("access_token").GetString());
			using var response = await api.GetAsync(Context);
			Assert.Equal(expected, response.StatusCode);
		}
	}

	[Fact]
	public async Task Promotion_blocks_an_existing_bearer_until_verification_and_preserves_the_proof_on_refresh()
	{
		var id = Guid.NewGuid();
		var username = $"verify-{id:N}";
		var password = $"New!9{id:N}";
		var clientId = $"proof-{id:N}";
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(School))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var user = new IdentityUser(id, username, username + "@example.invalid", School);
			user.SetEmailConfirmed(true);
			var users = scope.ServiceProvider.GetRequiredService<IdentityUserManager>();
			Assert.True((await users.CreateAsync(user, password)).Succeeded);
			await scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(new OpenIddictApplicationDescriptor
			{
				ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public,
				Permissions = { OpenIddictConstants.Permissions.Endpoints.Token,
					OpenIddictConstants.Permissions.GrantTypes.Password, OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
					OpenIddictConstants.Permissions.Scopes.Profile, OpenIddictConstants.Permissions.Scopes.Email,
					OpenIddictConstants.Permissions.Prefixes.Scope + "ShikshaMitra" }
			});
			await unit.CompleteAsync();
		}

		using var login = CreateAnonymousClient();
		login.BaseAddress = new Uri("https://localhost");
		login.DefaultRequestHeaders.Add("__tenant", School.ToString());
		using var api = Factory.CreateClient();
		api.BaseAddress = login.BaseAddress;
		api.DefaultRequestHeaders.Add("__tenant", School.ToString());
		api.DefaultRequestHeaders.Add("X-Test-Real-Bearer", "true");
		var credentials = new Dictionary<string, string>
		{
			["grant_type"] = "password", ["client_id"] = clientId, ["username"] = username, ["password"] = password,
			["scope"] = "openid profile email offline_access ShikshaMitra"
		};
		var original = await ExchangeAsync(credentials);
		await ExpectContextAsync(HttpStatusCode.OK);

		System.Data.Common.DbConnection connection;
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(School))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			connection = db.Database.GetDbConnection();
			db.Add(new PermissionGrant(Guid.NewGuid(), "Finance.Revenue.View", "U", id.ToString(), School));
			await unit.CompleteAsync();
		}
		await ExpectContextAsync(HttpStatusCode.Forbidden);
		using var begin = await api.PostAsJsonAsync(Setup + "begin", new { password });
		begin.EnsureSuccessStatusCode();
		var setup = (await begin.Content.ReadFromJsonAsync<AuthenticatorSetupDto>())!;
		Assert.True(string.IsNullOrEmpty(await StoredKeyAsync()));
		var app = new Totp(Base32Encoding.ToBytes(setup.SetupKey!));
		var invalidInitial = Enumerable.Range(0, 1000).Select(i => i.ToString("D6"))
			.First(c => !app.VerifyTotp(c, out _, new VerificationWindow(4, 4)));
		using (var denied = await api.PostAsJsonAsync(Setup + "confirm", new { setup.Ticket, code = invalidInitial }))
		{
			denied.EnsureSuccessStatusCode();
			Assert.Empty((await denied.Content.ReadFromJsonAsync<AuthenticatorConfirmationDto>())!.RecoveryCodes);
		}
		Assert.True(string.IsNullOrEmpty(await StoredKeyAsync()));
		using var confirm = await api.PostAsJsonAsync(Setup + "confirm", new { setup.Ticket, code = app.ComputeTotp() });
		confirm.EnsureSuccessStatusCode();
		var codes = (await confirm.Content.ReadFromJsonAsync<AuthenticatorConfirmationDto>())!.RecoveryCodes;
		Assert.Equal(10, codes.Length);
		await ExpectContextAsync(HttpStatusCode.Unauthorized);
		await ExchangeAsync(Refresh(original), HttpStatusCode.BadRequest);
		credentials["TwoFactorProvider"] = "Authenticator";
		credentials["TwoFactorCode"] = app.ComputeTotp();
		var verified = await ExchangeAsync(credentials);
		using (var reads = new SelectCommandCapture("TwoFactorEnabled", connection: connection))
		{
			await ExpectContextAsync(HttpStatusCode.OK);
			var account = Assert.Single(reads.Commands, sql => sql.Contains("SecurityStamp", StringComparison.Ordinal) &&
				!sql.Contains("PasswordHash", StringComparison.Ordinal));
			Assert.DoesNotContain("AbpPermissionGrants", account);
			Assert.DoesNotContain("AbpUserOrganizationUnits", account);
		}
		await ExchangeAsync(Refresh(verified));
		await ExpectContextAsync(HttpStatusCode.OK);

		async Task<AuthenticatorSetupDto> ReplaceAsync(string recoveryCode)
		{
			using var result = await api.PostAsJsonAsync(Setup + "begin", new { password, recoveryCode });
			result.EnsureSuccessStatusCode();
			return (await result.Content.ReadFromJsonAsync<AuthenticatorSetupDto>())!;
		}

		Assert.Null((await ReplaceAsync("invalid")).Ticket);
		var replacement = await ReplaceAsync(codes[0]);
		Assert.NotNull(replacement.Ticket);
		Assert.Null((await ReplaceAsync(codes[0])).Ticket);
		var next = new Totp(Base32Encoding.ToBytes(replacement.SetupKey!));
		async Task<string[]> VerifyAsync(string code)
		{
			using var result = await api.PostAsJsonAsync(Setup + "confirm", new { replacement.Ticket, code });
			result.EnsureSuccessStatusCode();
			return (await result.Content.ReadFromJsonAsync<AuthenticatorConfirmationDto>())!.RecoveryCodes;
		}

		var invalid = Enumerable.Range(0, 10).Select(i => i.ToString("D6"))
			.First(c => !next.VerifyTotp(c, out _, new VerificationWindow(4, 4)));
		Assert.Empty(await VerifyAsync(invalid));
		await factory.Mail.DidNotReceive().QueueAsync(username + "@example.invalid", Arg.Any<string>(), Arg.Any<string>(), false);
		credentials["TwoFactorCode"] = app.ComputeTotp();
		var before = await ExchangeAsync(credentials);
		Assert.Equal(10, (await VerifyAsync(next.ComputeTotp())).Length);
		await ExpectContextAsync(HttpStatusCode.Unauthorized);
		await ExchangeAsync(Refresh(before), HttpStatusCode.BadRequest);
		credentials["TwoFactorCode"] = next.ComputeTotp();
		await ExchangeAsync(credentials);
		await ExpectContextAsync(HttpStatusCode.OK);
		Assert.Empty(await VerifyAsync(next.ComputeTotp()));
		Assert.Null((await ReplaceAsync(codes[1])).Ticket);
		await factory.Mail.Received(1).QueueAsync(username + "@example.invalid", "ShikshaMitra authenticator changed",
			Arg.Is<string>(body => body.Contains("contact") && !body.Contains(replacement.SetupKey!) && !body.Contains(password)), false);

		async Task<string?> StoredKeyAsync()
		{
			using var scope = Factory.Services.CreateScope();
			using var school = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(School);
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var users = scope.ServiceProvider.GetRequiredService<IdentityUserManager>();
			var user = await users.GetByIdAsync(id);
			var key = await users.GetAuthenticatorKeyAsync(user);
			await unit.CompleteAsync();
			return key;
		}

		Dictionary<string, string> Refresh(JsonElement grant) => new()
		{
			["grant_type"] = "refresh_token", ["client_id"] = clientId,
			["refresh_token"] = grant.GetProperty("refresh_token").GetString()!
		};

		async Task<JsonElement> ExchangeAsync(Dictionary<string, string> body, HttpStatusCode expected = HttpStatusCode.OK)
		{
			using var response = await login.PostAsync("/connect/token", new FormUrlEncodedContent(body));
			Assert.Equal(expected, response.StatusCode);
			var result = await response.Content.ReadFromJsonAsync<JsonElement>();
			if (response.IsSuccessStatusCode)
				api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", result.GetProperty("access_token").GetString());
			return result;
		}

		async Task ExpectContextAsync(HttpStatusCode expected)
		{
			using var response = await api.GetAsync(Context);
			Assert.Equal(expected, response.StatusCode);
		}
	}
}
