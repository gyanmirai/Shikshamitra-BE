using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using ShikshaMitra.EntityFrameworkCore.Security;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.OpenIddict;
using Volo.Abp.Security.Claims;

namespace ShikshaMitra.OpenIddict;

// ABP still maps aliases and removes stale claims. Only replace the identity lookup
// when the configured principal's dynamic fields come entirely from the school directory.
public sealed class SchoolDynamicClaimsContributor : IdentityDynamicClaimsPrincipalContributor
{
	public static void Configure(AbpClaimsPrincipalFactoryOptions options)
	{
		// ABP discovers both contributors. Keep the original position and all other contributors.
		var contributors = options.DynamicContributors;
		contributors.Remove(typeof(SchoolDynamicClaimsContributor));
		var index = contributors.IndexOf(typeof(IdentityDynamicClaimsPrincipalContributor));
		if (index >= 0)
			contributors[index] = typeof(SchoolDynamicClaimsContributor);
	}

	public override async Task ContributeAsync(AbpClaimsPrincipalContributorContext context)
	{
		var identity = context.ClaimsPrincipal.Identities.FirstOrDefault();
		var http = context.GetRequiredService<IHttpContextAccessor>().HttpContext;
		var options = context.GetRequiredService<IOptions<AbpClaimsPrincipalFactoryOptions>>().Value;
		if (identity?.IsAuthenticated != true || identity.FindUserId() is not { } userId ||
			identity.FindTenantId() is not { } school || http == null || !http.Request.Path.StartsWithSegments("/api"))
		{
			await base.ContributeAsync(context);
			return;
		}

		if (context.GetRequiredService<ICurrentTenant>().Id != school)
		{
			context.ClaimsPrincipal = new ClaimsPrincipal(new ClaimsIdentity());
			return;
		}
		if (!Supports(options))
		{
			await base.ContributeAsync(context);
			return;
		}

		var rows = await context.GetRequiredService<SchoolIdentityReader>().ReadAsync(userId, http.RequestAborted);
		if (rows.Count == 0)
		{
			context.ClaimsPrincipal = new ClaimsPrincipal(new ClaimsIdentity());
			return;
		}
		if (rows.Any(row => row.RequiresPrincipalFactory))
		{
			await base.ContributeAsync(context);
			return;
		}

		var account = rows[0];
		var claims = new List<AbpDynamicClaim>
		{
			new(AbpClaimTypes.UserName, account.UserName),
			new(AbpClaimTypes.Name, Optional(account.Name)),
			new(AbpClaimTypes.SurName, Optional(account.Surname)),
			new(AbpClaimTypes.Email, Optional(account.Email)),
			new(AbpClaimTypes.EmailVerified, account.EmailConfirmed.ToString()),
			new(AbpClaimTypes.PhoneNumber, Optional(account.PhoneNumber)),
			new(AbpClaimTypes.PhoneNumberVerified, account.PhoneNumberConfirmed.ToString())
		};
		// A null sentinel also removes a role left in a token after the final membership was revoked.
		foreach (var role in rows.Select(row => row.Role).Distinct(StringComparer.Ordinal))
			claims.Add(new AbpDynamicClaim(AbpClaimTypes.Role, role));

		await AddDynamicClaimsAsync(context, identity, claims);
	}

	private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

	private static bool Supports(AbpClaimsPrincipalFactoryOptions options) =>
		options.DynamicClaims.SequenceEqual([
			AbpClaimTypes.UserName, AbpClaimTypes.Name, AbpClaimTypes.SurName, AbpClaimTypes.Role,
			AbpClaimTypes.Email, AbpClaimTypes.EmailVerified, AbpClaimTypes.PhoneNumber, AbpClaimTypes.PhoneNumberVerified
		]) &&
		options.Contributors.All(type => type == typeof(PermissionClaimsPrincipalContributor) ||
			type == typeof(OpenIddictClaimsPrincipalContributor));
}
