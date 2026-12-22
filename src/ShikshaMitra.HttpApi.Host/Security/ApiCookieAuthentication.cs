using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using System.Threading.Tasks;

namespace ShikshaMitra.Security;

public static class ApiCookieAuthentication
{
	public static void Configure(CookieAuthenticationOptions options)
	{
		var redirectToLogin = options.Events.OnRedirectToLogin;
		options.Events.OnRedirectToLogin = context =>
		{
			if (!context.Request.Path.StartsWithSegments("/api"))
				return redirectToLogin(context);

			context.Response.StatusCode = StatusCodes.Status401Unauthorized;
			context.Response.Headers.WWWAuthenticate = "Bearer";
			return Task.CompletedTask;
		};

		var redirectToAccessDenied = options.Events.OnRedirectToAccessDenied;
		options.Events.OnRedirectToAccessDenied = context =>
		{
			if (!context.Request.Path.StartsWithSegments("/api"))
				return redirectToAccessDenied(context);

			context.Response.StatusCode = StatusCodes.Status403Forbidden;
			return Task.CompletedTask;
		};
	}
}
