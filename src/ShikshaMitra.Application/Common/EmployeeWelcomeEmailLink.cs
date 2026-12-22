using System;

namespace ShikshaMitra.Common;

public static class EmployeeWelcomeEmailLink
{
	private static string ApplicationRoot(string? clientUrl)
	{
		if (!Uri.TryCreate(clientUrl?.Trim(), UriKind.Absolute, out var client) ||
			(client.Scheme != Uri.UriSchemeHttps && client.Scheme != Uri.UriSchemeHttp) ||
			!string.IsNullOrEmpty(client.UserInfo) || !string.IsNullOrEmpty(client.Query) || !string.IsNullOrEmpty(client.Fragment))
			throw new InvalidOperationException("App:ClientUrl must be an absolute HTTP(S) application root without credentials, query or fragment.");

		if (client.Scheme != Uri.UriSchemeHttps && !client.IsLoopback)
			throw new InvalidOperationException("Staff account setup requires HTTPS outside loopback.");

		return client.AbsoluteUri.TrimEnd('/');
	}

	public static string Build(string? clientUrl, string? schoolCode)
	{
		var login = ApplicationRoot(clientUrl) + "/login";
		return string.IsNullOrWhiteSpace(schoolCode)
			? login
			: login + "?organization=" + Uri.EscapeDataString(schoolCode.Trim());
	}

	public static string BuildSetup(string? clientUrl, Guid userId, Guid tenantId, string token)
	{
		if (userId == Guid.Empty || tenantId == Guid.Empty || string.IsNullOrWhiteSpace(token))
			throw new InvalidOperationException("A staff account, school and setup token are required.");

		// A fragment stays out of web server request logs and referrer headers.
		return ApplicationRoot(clientUrl) + $"/account/reset-password?userId={userId:D}&tenantId={tenantId:D}" +
			"#resetToken=" + Uri.EscapeDataString(token);
	}
}
