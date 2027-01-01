using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Middleware;

public sealed class UserSessionProof(
	IDataProtectionProvider protection, IConfiguration configuration, IOptionsMonitor<OpenIddictServerOptions> tokenOptions,
	IOpenIddictApplicationManager applications)
	: ITransientDependency
{
	internal const string ClaimName = "sm_session";
	private readonly ITimeLimitedDataProtector tickets = protection
		.CreateProtector("ShikshaMitra.UserSession.v1").ToTimeLimitedDataProtector();

	public Task IssueBrowserAsync(ClaimsPrincipal principal, Guid id, Guid? tenant, string currentStamp,
		string? authenticatedStamp, DateTimeOffset deadline, string? clientId = null)
	{
		if (string.IsNullOrEmpty(authenticatedStamp) || !string.Equals(currentStamp, authenticatedStamp, StringComparison.Ordinal))
			throw new InvalidOperationException("The browser session is no longer available.");
		return IssueAsync(principal, id, tenant, authenticatedStamp, clientId, deadline);
	}

	public async Task IssueAsync(ClaimsPrincipal principal, Guid id, Guid? tenant, string stamp, string? clientId = null,
		DateTimeOffset? maximumExpiry = null)
	{
		if (string.IsNullOrEmpty(stamp)) throw new InvalidOperationException("The account has no security stamp.");
		var expires = DateTimeOffset.UtcNow.AddHours(Math.Clamp(configuration.GetValue("Security:SessionMaxHours", 12), 1, 24));
		if (maximumExpiry is { } maximum && maximum < expires) expires = maximum;
		if (expires <= DateTimeOffset.UtcNow) throw new InvalidOperationException("The authenticated session has expired.");
		principal.SetClaim(ClaimName, tickets.Protect(Binding(id, tenant, stamp), expires));
		await ApplyLifetimeAsync(principal, expires, clientId);
	}

	public bool IsVerified(ClaimsPrincipal principal, Guid id, Guid? tenant, string? stamp) =>
		!string.IsNullOrEmpty(stamp) && TryRead(principal, out var binding, out _) &&
		string.Equals(binding, Binding(id, tenant, stamp), StringComparison.Ordinal);

	public static bool IsPresent(ClaimsPrincipal principal) => principal.HasClaim(claim => claim.Type == ClaimName);

	public async Task ContinueAsync(ClaimsPrincipal principal, string? clientId = null)
	{
		if (!TryRead(principal, out _, out var expires))
			throw new InvalidOperationException("The authenticated session is no longer available.");
		await ApplyLifetimeAsync(principal, expires, clientId);
	}

	private async Task ApplyLifetimeAsync(ClaimsPrincipal principal, DateTimeOffset expires, string? clientId)
	{
		var application = string.IsNullOrEmpty(clientId) ? null : await applications.FindByClientIdAsync(clientId);
		var settings = application == null ? null : await applications.GetSettingsAsync(application);
		var remaining = expires - DateTimeOffset.UtcNow;
		if (remaining <= TimeSpan.Zero) throw new InvalidOperationException("The authenticated session has expired.");
		var options = tokenOptions.CurrentValue;
		var access = principal.GetAccessTokenLifetime() ?? ClientLifetime(settings, OpenIddictConstants.Settings.TokenLifetimes.AccessToken)
			?? options.AccessTokenLifetime;
		var refresh = principal.GetRefreshTokenLifetime() ?? ClientLifetime(settings, OpenIddictConstants.Settings.TokenLifetimes.RefreshToken)
			?? options.RefreshTokenLifetime;
		principal.SetAccessTokenLifetime(Shorter(remaining, access));
		principal.SetRefreshTokenLifetime(Shorter(remaining, refresh));
		principal.FindFirst(ClaimName)?.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
	}

	private static TimeSpan? ClientLifetime(IReadOnlyDictionary<string, string>? settings, string key) =>
		settings != null && settings.TryGetValue(key, out var value) &&
		TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var lifetime) ? lifetime : null;

	private bool TryRead(ClaimsPrincipal principal, out string? binding, out DateTimeOffset expires)
	{
		binding = null;
		expires = default;
		var proof = principal.FindFirst(ClaimName)?.Value;
		if (string.IsNullOrEmpty(proof)) return false;
		try
		{
			binding = tickets.Unprotect(proof, out expires);
			return expires > DateTimeOffset.UtcNow;
		}
		catch (Exception error) when (error is CryptographicException or FormatException) { return false; }
	}

	private static TimeSpan Shorter(TimeSpan remaining, TimeSpan? configured) =>
		configured is { } limit && limit < remaining ? limit : remaining;

	private static string Binding(Guid id, Guid? tenant, string stamp) => $"{tenant:N}/{id:N}/{stamp}";
}
