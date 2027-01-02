using System;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using ShikshaMitra.Diagnostics;

namespace ShikshaMitra.Common.Middleware;

public sealed class ApiRequestTimingMiddleware(RequestDelegate next,
	ILogger<ApiRequestTimingMiddleware> logger, IConfiguration configuration, IWebHostEnvironment? environment = null)
{
	private readonly bool _includePhases = ApiRequestTimingCheckpoints.IsEnabled(configuration, environment);
	private readonly double _slowRequestMilliseconds = ReadThreshold(configuration["PerformanceDiagnostics:SlowRequestMilliseconds"]);

	public async Task InvokeAsync(HttpContext context)
	{
		if (!context.Request.Path.StartsWithSegments("/api"))
		{
			await next(context);
			return;
		}

		var path = context.Request.Path;
		var trackPayrollRead = HttpMethods.IsGet(context.Request.Method) &&
			(path == "/api/payroll/run/register" || path == "/api/payroll/run/previews/current");
		using var timing = ApiRequestTimingScope.Start(trackPayrollRead);
		if (_includePhases && HttpMethods.IsGet(context.Request.Method) && path == "/api/hr/attendance/register/grouped")
			timing.TrackRegister();
		string? payrollPhases = null;
		context.Response.OnStarting(() =>
		{
			// Timing at response start can be compared directly with the browser's TTFB.
			var header = string.Format(CultureInfo.InvariantCulture,
				"app;dur={0:F2}, db;dur={1:F2}, db-open;dur={2:F2}",
				timing.ElapsedMilliseconds, timing.CommandMilliseconds, timing.ConnectionMilliseconds);
			if (_includePhases)
			{
				if (timing.FormatRegisterPhases() is { } register)
					header += ", " + register;
				var phase = timing.ReadPhases();
				header += Metric("pre-auth", phase.BeforeAuth) + Metric("auth", phase.Auth) +
					Metric("post-auth", phase.AfterAuth) + Metric("endpoint", phase.Endpoint);
			}
			context.Response.Headers.Append("Server-Timing", header);
			payrollPhases = timing.FormatPayrollPhases();
			if (payrollPhases != null)
				context.Response.Headers.Append("Server-Timing", payrollPhases);
			return Task.CompletedTask;
		});
		try
		{
			await next(context);
		}
		finally
		{
			if (context.Response.StatusCode == StatusCodes.Status401Unauthorized)
			{
				var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "/api (unmatched)";
				logger.LogWarning("ApiAuthenticationChallenge TraceId={TraceId} Method={Method} Route={Route} AuthenticatedPrincipal={AuthenticatedPrincipal} HasAuthorizationHeader={HasAuthorizationHeader}",
					context.TraceIdentifier, context.Request.Method, route,
					context.User.Identity?.IsAuthenticated == true, context.Request.Headers.ContainsKey("Authorization"));
			}
			if (timing.ElapsedMilliseconds >= _slowRequestMilliseconds)
			{
				// Route templates exclude query strings and applicant/document identifiers.
				var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "/api (unmatched)";
				logger.LogWarning("SlowApiRequest TraceId={TraceId} Method={Method} Route={Route} StatusCode={StatusCode} ElapsedMs={ElapsedMs} DbCommandCount={DbCommandCount} DbCommandMs={DbCommandMs} MaxDbCommandMs={MaxDbCommandMs} DbConnectionOpenMs={DbConnectionOpenMs} DbOpenCount={DbOpenCount} PgPhysicalOpens={PgPhysicalOpens} PgPhysicalOpenMs={PgPhysicalOpenMs} PgPoolWaits={PgPoolWaits} PgPoolWaitMs={PgPoolWaitMs} PayrollPhases={PayrollPhases}",
					context.TraceIdentifier, context.Request.Method, route, context.Response.StatusCode,
					timing.ElapsedMilliseconds, timing.CommandCount, timing.CommandMilliseconds,
					timing.MaxCommandMilliseconds, timing.ConnectionMilliseconds, timing.ConnectionCount,
					timing.PhysicalOpenCount, timing.PhysicalOpenMilliseconds, timing.PoolWaitCount,
					timing.PoolWaitMilliseconds, payrollPhases);
			}
		}
	}

	private static string Metric(string name, double? milliseconds) => milliseconds.HasValue
		? string.Create(CultureInfo.InvariantCulture, $", {name};dur={milliseconds.Value:F2}")
		: "";

	private static double ReadThreshold(string? value) =>
		double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold) &&
		double.IsFinite(threshold) && threshold >= 0 ? threshold : 2000;
}

public static class ApiRequestTimingCheckpoints
{
	public static bool IsEnabled(IConfiguration configuration, IWebHostEnvironment? environment) =>
		configuration.GetValue<bool?>("PerformanceDiagnostics:IncludeRequestPhases") ?? environment?.IsStaging() == true;

	public static IApplicationBuilder BeforeAuth(IApplicationBuilder app) =>
		Use(app, scope => scope.MarkBeforeAuth());

	public static IApplicationBuilder AfterAuth(IApplicationBuilder app) =>
		Use(app, scope => scope.MarkAfterAuth());

	public static IApplicationBuilder BeforeEndpoint(IApplicationBuilder app) =>
		Use(app, scope => scope.MarkBeforeEndpoint());

	private static IApplicationBuilder Use(IApplicationBuilder app, Action<ApiRequestTimingScope> record) =>
		app.Use(next => context =>
		{
			if (ApiRequestTimingScope.Current is { } scope) record(scope);
			return next(context);
		});
}
