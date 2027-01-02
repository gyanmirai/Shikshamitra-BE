using System;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;

namespace ShikshaMitra.Security;

public static class ApiCookieAuthentication
{
	internal const string SessionDeadline = "sm_session_deadline";

	public static void ConfigureSessionLifetime(CookieAuthenticationOptions options, TimeSpan maximum)
	{
		options.ExpireTimeSpan = maximum;
		options.SlidingExpiration = false;
		var signingIn = options.Events.OnSigningIn;
		options.Events.OnSigningIn = async context =>
		{
			await signingIn(context);
			var deadline = DateTimeOffset.UtcNow.Add(maximum);
			if (context.Properties.ExpiresUtc is { } requested && requested < deadline) deadline = requested;
			context.Properties.ExpiresUtc = deadline;
			context.Properties.Items[SessionDeadline] = deadline.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
		};

		var validate = options.Events.OnValidatePrincipal;
		options.Events.OnValidatePrincipal = async context =>
		{
			if (GetSessionDeadline(context.Properties) is not { } deadline || deadline <= DateTimeOffset.UtcNow)
			{
				context.RejectPrincipal();
				await context.HttpContext.SignOutAsync(context.Scheme.Name);
				return;
			}
			var tenant = context.HttpContext.RequestServices.GetRequiredService<ICurrentTenant>();
			var schoolClaim = context.Principal?.FindFirst(AbpClaimTypes.TenantId)?.Value;
			if (schoolClaim != null && !Guid.TryParse(schoolClaim, out _))
			{
				context.RejectPrincipal();
				return;
			}
			using var scope = tenant.Change(Guid.TryParse(schoolClaim, out var school) ? school : null);
			await validate(context);
		};
	}

	internal static DateTimeOffset? GetSessionDeadline(AuthenticationProperties? properties)
	{
		if (properties == null || !properties.Items.TryGetValue(SessionDeadline, out var value) ||
			!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
			seconds < 0 || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds()) return null;
		var deadline = DateTimeOffset.FromUnixTimeSeconds(seconds);
		return properties.ExpiresUtc is { } expires && expires < deadline ? expires : deadline;
	}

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
