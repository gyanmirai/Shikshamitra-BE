using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Security;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Security.Tests;

public class ApiCookieAuthentication_Tests
{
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
