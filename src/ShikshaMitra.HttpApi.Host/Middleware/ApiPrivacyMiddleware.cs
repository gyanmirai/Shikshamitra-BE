using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace ShikshaMitra.Common.Middleware;

public sealed class ApiPrivacyMiddleware(RequestDelegate next)
{
	public Task InvokeAsync(HttpContext context)
	{
		if (context.Request.Path.StartsWithSegments("/api"))
			context.Response.OnStarting(ApplyHeaders, context.Response);

		return next(context);
	}

	private static Task ApplyHeaders(object state)
	{
		var response = (HttpResponse)state;
		var headers = response.Headers;
		headers.XContentTypeOptions = "nosniff";
		var revalidatedAsset = response.StatusCode is 200 or 304 &&
			headers.CacheControl.Count == 1 &&
			string.Equals(headers.CacheControl[0], "private, no-cache", StringComparison.OrdinalIgnoreCase) &&
			!string.IsNullOrEmpty(headers.ETag) && headers.ContentDisposition.Count == 0 &&
			(response.HttpContext.Request.Path == "/api/institute-setup/school-identity/branding/logo" ||
			 response.HttpContext.Request.Path == "/api/institute-setup/school-identity/branding/banner");
		if (!revalidatedAsset)
		{
			headers.CacheControl = "private, no-store, no-cache";
			headers.Pragma = "no-cache";
			headers.Expires = "0";
		}
		return Task.CompletedTask;
	}
}
