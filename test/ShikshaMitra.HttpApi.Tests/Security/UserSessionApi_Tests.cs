using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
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
	public async Task Ordinary_account_password_change_revokes_the_access_and_latest_refresh_token()
	{
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var id = Guid.NewGuid();
		var username = $"session-{id:N}";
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

		Dictionary<string, string> Password(string password) => new() {
			["grant_type"] = "password", ["client_id"] = clientId, ["username"] = username, ["password"] = password,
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
