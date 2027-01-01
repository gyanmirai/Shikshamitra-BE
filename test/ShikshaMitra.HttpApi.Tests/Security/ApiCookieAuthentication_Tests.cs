using System;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using ShikshaMitra.Security;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Security.Tests;

public class ApiCookieAuthentication_Tests
{
	[Fact]
	public async Task Browser_cookies_keep_a_fixed_deadline_and_check_the_school_stamp()
	{
		var school = Guid.NewGuid();
		var tenant = Substitute.For<ICurrentTenant>();
		var validationCalls = 0;
		var revoked = false;
		var scheme = CookieAuthenticationDefaults.AuthenticationScheme;
		using var server = new TestServer(new WebHostBuilder()
			.ConfigureServices(services =>
			{
				services.AddSingleton(tenant);
				services.AddAuthentication(scheme).AddCookie(options =>
				{
					options.Events.OnValidatePrincipal = context =>
					{
						validationCalls++;
						if (revoked) context.RejectPrincipal();
						return Task.CompletedTask;
					};
					ApiCookieAuthentication.Configure(options);
					ApiCookieAuthentication.ConfigureSessionLifetime(options, TimeSpan.FromHours(1));
				});
			})
			.Configure(app => app.Run(async context =>
			{
				if (context.Request.Path == "/login")
				{
					var principal = new ClaimsPrincipal(new ClaimsIdentity([
						new Claim(ClaimTypes.NameIdentifier, "synthetic-account"),
						new Claim(AbpClaimTypes.TenantId, school.ToString())
					], scheme));
					await context.SignInAsync(scheme, principal, new AuthenticationProperties
					{ ExpiresUtc = DateTimeOffset.UtcNow.AddDays(14), IsPersistent = true });
					return;
				}
				if (!(await context.AuthenticateAsync(scheme)).Succeeded) await context.ChallengeAsync(scheme);
			})));
		using var client = server.CreateClient();
		using var login = await client.GetAsync("/login");
		var cookie = login.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
		var options = server.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
		options.SlidingExpiration.ShouldBeFalse();
		var ticket = options.TicketDataFormat.Unprotect(cookie[(cookie.IndexOf('=') + 1)..])!;
		ticket.Properties.ExpiresUtc!.Value.ShouldBeLessThanOrEqualTo(DateTimeOffset.UtcNow.AddHours(1));
		ticket.Properties.ExpiresUtc!.Value.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(59));
		client.DefaultRequestHeaders.Add("Cookie", cookie);
		using var active = await client.GetAsync("/api/test");
		active.StatusCode.ShouldBe(HttpStatusCode.OK);
		tenant.Received(1).Change(school);
		validationCalls.ShouldBe(1);
		revoked = true;
		using var stale = await client.GetAsync("/api/test");
		stale.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		validationCalls.ShouldBe(2);

		// Tickets issued without the fixed deadline must authenticate again.
		client.DefaultRequestHeaders.Remove("Cookie");
		var legacy = new AuthenticationTicket(ticket.Principal, new AuthenticationProperties
		{ ExpiresUtc = DateTimeOffset.UtcNow.AddHours(1), IssuedUtc = DateTimeOffset.UtcNow }, scheme);
		client.DefaultRequestHeaders.Add("Cookie", $"{options.Cookie.Name}={options.TicketDataFormat.Protect(legacy)}");
		using var rejected = await client.GetAsync("/api/test");
		rejected.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		validationCalls.ShouldBe(2);
		client.DefaultRequestHeaders.Remove("Cookie");
		legacy.Properties.Items["sm_session_deadline"] = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
		client.DefaultRequestHeaders.Add("Cookie", $"{options.Cookie.Name}={options.TicketDataFormat.Protect(legacy)}");
		using var expired = await client.GetAsync("/api/test");
		expired.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		validationCalls.ShouldBe(2);
	}

	[Theory]
	[InlineData("/api/payroll/run/register", false, HttpStatusCode.Unauthorized)]
	[InlineData("/api/employees/123", false, HttpStatusCode.Unauthorized)]
	[InlineData("/api/payroll/salary-slips/availability", false, HttpStatusCode.Unauthorized)]
	[InlineData("/api/payroll/run/register", true, HttpStatusCode.Forbidden)]
	[InlineData("/Account/Manage", false, HttpStatusCode.Redirect)]
	[InlineData("/Account/Manage", true, HttpStatusCode.Redirect)]
	public async Task Cookie_challenges_preserve_api_status_and_browser_redirects(
		string path, bool forbid, HttpStatusCode expectedStatus)
	{
		using var server = new TestServer(new WebHostBuilder()
			.ConfigureServices(services => services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
				.AddCookie(ApiCookieAuthentication.Configure))
			.Configure(app => app.Run(context => forbid
				? context.ForbidAsync()
				: context.ChallengeAsync())));
		using var client = server.CreateClient();
		using var response = await client.GetAsync(path);

		response.StatusCode.ShouldBe(expectedStatus);
		if (expectedStatus == HttpStatusCode.Redirect)
			response.Headers.Location.ShouldNotBeNull();
		else
			response.Headers.Location.ShouldBeNull();
		if (expectedStatus == HttpStatusCode.Unauthorized)
			response.Headers.WwwAuthenticate.ToString().ShouldBe("Bearer");
	}
}
