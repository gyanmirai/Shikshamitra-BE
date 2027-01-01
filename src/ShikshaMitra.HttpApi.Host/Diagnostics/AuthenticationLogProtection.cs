using System;
using System.Collections.Generic;
using Serilog.Core;
using Serilog.Events;

namespace ShikshaMitra.Diagnostics;

public sealed class AuthenticationLogProtection : ILogEventEnricher, ILogEventFilter
{
	private static readonly HashSet<string> PrivateFields = new(StringComparer.OrdinalIgnoreCase)
	{
		"UserName", "Email", "Password", "NewPassword", "CurrentPassword",
		"TwoFactorCode", "RecoveryCode", "TwoFactorToken", "AuthenticatorKey",
		"SetupKey", "RecoveryCodes", "Ticket", "VerificationCode",
		"ClientSecret", "AccessToken", "RefreshToken", "IdToken", "Authorization",
		"client_secret", "access_token", "refresh_token", "id_token"
	};

	// ABP also emits an interpolated warning with the inactive account's username and ID.
	// Keep the separate structured sign-in failure with its redacted actor and reason.
	public bool IsEnabled(LogEvent logEvent) =>
		!logEvent.MessageTemplate.Text.StartsWith("The user is not active therefore cannot login!", StringComparison.Ordinal);

	public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
	{
		var accountEvent = logEvent.MessageTemplate.Text.Contains("username", StringComparison.OrdinalIgnoreCase)
			|| (logEvent.Properties.TryGetValue("RequestPath", out var path) &&
				path is ScalarValue { Value: string route } &&
				route.TrimEnd('/').Equals("/connect/token", StringComparison.OrdinalIgnoreCase));

		foreach (var field in logEvent.Properties.Keys)
		{
			if (PrivateFields.Contains(field) || (accountEvent &&
				(field.Equals("Id", StringComparison.OrdinalIgnoreCase) ||
				 field.Equals("UserId", StringComparison.OrdinalIgnoreCase) ||
				 field.Equals("QueryString", StringComparison.OrdinalIgnoreCase) &&
				 logEvent.Properties[field] is ScalarValue { Value: string { Length: > 0 } })))
			{
				logEvent.AddOrUpdateProperty(propertyFactory.CreateProperty(field, "[redacted]"));
			}
		}
	}
}
