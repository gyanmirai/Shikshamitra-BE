using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Security;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Security)]
public class UserSessionApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	[Fact]
	public async Task Ordinary_account_password_change_and_global_logout_revoke_existing_sessions()
	{
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var id = Guid.NewGuid();
		var username = $"session-{id:N}";
		var neighborId = Guid.NewGuid();
		var neighborUsername = $"session-{neighborId:N}";
		var neighborPassword = $"Meadow!9{neighborId:N}";
		var originalPassword = $"Forest!9{id:N}";
		var newPassword = $"Harbor!8{Guid.NewGuid():N}";
		var clientId = $"session-proof-{id:N}";
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var user = new IdentityUser(id, username, username + "@example.invalid", school);
			user.SetEmailConfirmed(true);
			Assert.True((await scope.ServiceProvider.GetRequiredService<IdentityUserManager>().CreateAsync(user, originalPassword)).Succeeded);
			var neighbor = new IdentityUser(neighborId, neighborUsername, neighborUsername + "@example.invalid", school);
			neighbor.SetEmailConfirmed(true);
			Assert.True((await scope.ServiceProvider.GetRequiredService<IdentityUserManager>().CreateAsync(neighbor, neighborPassword)).Succeeded);
			await scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(new OpenIddictApplicationDescriptor {
				ClientId = clientId,
				ClientType = OpenIddictConstants.ClientTypes.Public,
				Permissions = {
					OpenIddictConstants.Permissions.Endpoints.Token,
					OpenIddictConstants.Permissions.GrantTypes.Password,
					OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
					OpenIddictConstants.Permissions.Scopes.Profile,
					OpenIddictConstants.Permissions.Scopes.Email,
					OpenIddictConstants.Permissions.Prefixes.Scope + "ShikshaMitra"
				}
			});
			await unit.CompleteAsync();
		}

		using var login = CreateAnonymousClient();
		login.BaseAddress = new Uri("https://localhost");
		login.DefaultRequestHeaders.Add("__tenant", school.ToString());
		using var api = Factory.CreateClient();
		api.BaseAddress = login.BaseAddress;
		api.DefaultRequestHeaders.Add("__tenant", school.ToString());
		api.DefaultRequestHeaders.Add("X-Test-Real-Bearer", "true");
		using var anonymousRevocation = await login.PostAsJsonAsync("/api/security/me/sessions/revoke-all", new { password = originalPassword });
		Assert.Equal(HttpStatusCode.Unauthorized, anonymousRevocation.StatusCode);
		var neighborSession = await ExchangeAsync(Password(neighborPassword, neighborUsername));

		var original = await ExchangeAsync(Password(originalPassword));
		SetBearer(original);
		await ExpectContextAsync(HttpStatusCode.OK);
		var renewed = await ExchangeAsync(Refresh(original));
		SetBearer(renewed);
		await ExpectContextAsync(HttpStatusCode.OK);

		using var change = await api.PostAsJsonAsync("/api/account/my-profile/change-password",
			new { currentPassword = originalPassword, newPassword });
		change.EnsureSuccessStatusCode();
		await ExpectContextAsync(HttpStatusCode.Unauthorized);
		await ExchangeAsync(Refresh(renewed), HttpStatusCode.BadRequest);
		await ExchangeAsync(Password(originalPassword), HttpStatusCode.BadRequest);
		var replacement = await ExchangeAsync(Password(newPassword));
		SetBearer(replacement);
		await ExpectContextAsync(HttpStatusCode.OK);
		var newRefresh = await ExchangeAsync(Refresh(replacement));
		SetBearer(newRefresh);
		await ExpectContextAsync(HttpStatusCode.OK);

		var secondSession = await ExchangeAsync(Password(newPassword));
		SetBearer(secondSession);
		await ExpectContextAsync(HttpStatusCode.OK);

		using var denied = await api.PostAsJsonAsync("/api/security/me/sessions/revoke-all", new { password = originalPassword });
		Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
		await ExpectContextAsync(HttpStatusCode.OK);
		using var missing = await api.PostAsJsonAsync("/api/security/me/sessions/revoke-all", new { password = "" });
		Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
		await ExpectContextAsync(HttpStatusCode.OK);
		using var revokeAll = await api.PostAsJsonAsync("/api/security/me/sessions/revoke-all", new { password = newPassword });
		Assert.Equal(HttpStatusCode.NoContent, revokeAll.StatusCode);
		Assert.True(revokeAll.Headers.CacheControl?.NoStore);
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<AuthenticationDbContext>>().GetDbContextAsync();
			var events = await db.SecurityLogs.AsNoTracking().Where(log => log.UserId == id && log.TenantId == school &&
				log.Action == "AllSessionsRevoked").ToListAsync();
			var securityEvent = Assert.Single(events);
			Assert.DoesNotContain(newPassword, JsonSerializer.Serialize(securityEvent.ExtraProperties));
			await unit.CompleteAsync();
		}
		await ExpectContextAsync(HttpStatusCode.Unauthorized);
		SetBearer(newRefresh);
		await ExpectContextAsync(HttpStatusCode.Unauthorized);
		await ExchangeAsync(Refresh(secondSession), HttpStatusCode.BadRequest);
		await ExchangeAsync(Refresh(newRefresh), HttpStatusCode.BadRequest);
		SetBearer(neighborSession);
		await ExpectContextAsync(HttpStatusCode.OK);
		var neighborRefresh = await ExchangeAsync(Refresh(neighborSession));
		SetBearer(neighborRefresh);
		await ExpectContextAsync(HttpStatusCode.OK);
		var afterLogout = await ExchangeAsync(Password(newPassword));
		SetBearer(afterLogout);
		await ExpectContextAsync(HttpStatusCode.OK);

		Dictionary<string, string> Password(string password, string? account = null) => new() {
			["grant_type"] = "password", ["client_id"] = clientId, ["username"] = account ?? username, ["password"] = password,
			["scope"] = "openid profile email offline_access ShikshaMitra"
		};
		Dictionary<string, string> Refresh(JsonElement grant) => new() {
			["grant_type"] = "refresh_token", ["client_id"] = clientId,
			["refresh_token"] = grant.GetProperty("refresh_token").GetString()!
		};
		async Task<JsonElement> ExchangeAsync(Dictionary<string, string> body, HttpStatusCode expected = HttpStatusCode.OK)
		{
			using var response = await login.PostAsync("/connect/token", new FormUrlEncodedContent(body));
			Assert.Equal(expected, response.StatusCode);
			var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
			if (expected != HttpStatusCode.OK) Assert.False(payload.TryGetProperty("access_token", out _));
			return payload;
		}
		void SetBearer(JsonElement token) => api.DefaultRequestHeaders.Authorization =
			new AuthenticationHeaderValue("Bearer", token.GetProperty("access_token").GetString());
		async Task ExpectContextAsync(HttpStatusCode expected)
		{
			using var response = await api.GetAsync("/api/host/session-context");
			Assert.Equal(expected, response.StatusCode);
		}
	}
}
