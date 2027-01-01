using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Security;

public sealed class BrowserSessionFactory : ShikshaMitraApiTestFactory
{
	protected override bool UseNativeIdentityCookies => true;
	protected override bool IncludeHrFixtures => false;
}

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Security)]
public class BrowserSessionApi_Tests(BrowserSessionFactory factory) : ShikshaMitraApiTestBase(factory), IClassFixture<BrowserSessionFactory>
{
	[Fact]
	public async Task Global_logout_rejects_the_prior_native_browser_cookie_and_authorization_grant()
	{
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var id = Guid.NewGuid();
		var username = $"browser-session-{id:N}";
		var password = $"Forest!9{id:N}";
		var clientId = $"browser-proof-{id:N}";
		var redirect = new Uri("https://localhost/callback");
		string cookie;
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var user = new IdentityUser(id, username, username + "@example.invalid", school);
			user.SetEmailConfirmed(true);
			Assert.True((await scope.ServiceProvider.GetRequiredService<IdentityUserManager>().CreateAsync(user, password)).Succeeded);
			await scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(new OpenIddictApplicationDescriptor
			{
				ClientId = clientId,
				ClientType = OpenIddictConstants.ClientTypes.Public,
				ConsentType = OpenIddictConstants.ConsentTypes.Implicit,
				RedirectUris = { redirect },
				Permissions = {
					OpenIddictConstants.Permissions.Endpoints.Authorization,
					OpenIddictConstants.Permissions.Endpoints.Token,
					OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode,
					OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
					OpenIddictConstants.Permissions.ResponseTypes.Code,
					OpenIddictConstants.Permissions.Scopes.Profile,
					OpenIddictConstants.Permissions.Prefixes.Scope + "ShikshaMitra"
				},
				Requirements = { OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange }
			});
			var principal = await scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>().CreateUserPrincipalAsync(user);
			var deadline = DateTimeOffset.UtcNow.AddMinutes(10);
			var properties = new AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow, ExpiresUtc = deadline };
			properties.Items["sm_session_deadline"] = deadline.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
			var scheme = IdentityConstants.ApplicationScheme;
			var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
			cookie = $"{options.Cookie.Name}={options.TicketDataFormat.Protect(new AuthenticationTicket(principal, properties, scheme))}";
			await unit.CompleteAsync();
		}

		using var browser = Factory.CreateClient(new WebApplicationFactoryClientOptions
		{ BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false });
		browser.DefaultRequestHeaders.Add("X-Skip-Auth", "true");
		browser.DefaultRequestHeaders.Add("__tenant", school.ToString());
		browser.DefaultRequestHeaders.Add("Cookie", cookie);
		var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
		var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
		var authorize = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
		{
			["client_id"] = clientId, ["redirect_uri"] = redirect.AbsoluteUri, ["response_type"] = "code",
			["scope"] = "openid profile offline_access ShikshaMitra", ["prompt"] = "none",
			["code_challenge"] = challenge, ["code_challenge_method"] = "S256"
		});
		using var authorization = await browser.GetAsync(authorize);
		Assert.Equal(HttpStatusCode.Redirect, authorization.StatusCode);
		var code = QueryHelpers.ParseQuery(authorization.Headers.Location!.Query)["code"].ToString();
		Assert.False(string.IsNullOrEmpty(code));
		using var tokenClient = CreateAnonymousClient();
		tokenClient.BaseAddress = browser.BaseAddress;
		tokenClient.DefaultRequestHeaders.Add("__tenant", school.ToString());
		using var exchange = await tokenClient.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
		{
			["grant_type"] = "authorization_code", ["client_id"] = clientId, ["redirect_uri"] = redirect.AbsoluteUri,
			["code"] = code, ["code_verifier"] = verifier
		}));
		Assert.Equal(HttpStatusCode.OK, exchange.StatusCode);
		var token = await exchange.Content.ReadFromJsonAsync<JsonElement>();
		Assert.InRange(token.GetProperty("expires_in").GetInt32(), 1, 600);
		using var api = Factory.CreateClient();
		api.BaseAddress = browser.BaseAddress;
		api.DefaultRequestHeaders.Add("__tenant", school.ToString());
		api.DefaultRequestHeaders.Add("X-Test-Real-Bearer", "true");
		api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("access_token").GetString());
		using var initial = await api.GetAsync("/api/host/session-context");
		Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
		using var revoke = await api.PostAsJsonAsync("/api/security/me/sessions/revoke-all", new { password });
		Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
		using var stale = await api.GetAsync("/api/host/session-context");
		Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
		using var staleAuthorization = await browser.GetAsync(authorize);
		Assert.Equal(HttpStatusCode.Redirect, staleAuthorization.StatusCode);
		var error = QueryHelpers.ParseQuery(staleAuthorization.Headers.Location!.Query);
		Assert.Equal("login_required", error["error"].ToString());
		Assert.False(error.ContainsKey("code"));
	}
}
