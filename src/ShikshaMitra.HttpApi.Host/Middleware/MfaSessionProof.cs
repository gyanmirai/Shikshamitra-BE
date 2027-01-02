using System;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using OpenIddict.Abstractions;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Middleware;

public sealed class MfaSessionProof(IDataProtectionProvider protection, IConfiguration configuration) : ITransientDependency
{
	private const string ClaimName = "sm_mfa";
	private readonly ITimeLimitedDataProtector tickets = protection
		.CreateProtector("ShikshaMitra.MfaSession.v1").ToTimeLimitedDataProtector();

	public void Issue(ClaimsPrincipal principal, Guid id, Guid? tenant, string stamp)
	{
		var proof = tickets.Protect(Binding(id, tenant, stamp), TimeSpan.FromHours(Math.Clamp(configuration.GetValue("Security:MfaSessionHours", 12), 1, 24)));
		principal.SetClaim(ClaimName, proof);
		IncludeInAccessToken(principal);
	}

	public static void IncludeInAccessToken(ClaimsPrincipal principal) =>
		principal.FindFirst(ClaimName)?.SetDestinations(OpenIddictConstants.Destinations.AccessToken);

	public static bool IsPresent(ClaimsPrincipal principal) => principal.HasClaim(claim => claim.Type == ClaimName);

	public bool IsVerified(ClaimsPrincipal principal, Guid id, Guid? tenant, string? stamp)
	{
		var proof = principal.FindFirst(ClaimName)?.Value;
		if (string.IsNullOrEmpty(stamp) || string.IsNullOrEmpty(proof)) return false;
		try
		{
			return tickets.Unprotect(proof) == Binding(id, tenant, stamp);
		}
		catch (CryptographicException)
		{
			return false;
		}
	}

	private static string Binding(Guid id, Guid? tenant, string stamp) => $"{tenant:N}/{id:N}/{stamp}";
}
