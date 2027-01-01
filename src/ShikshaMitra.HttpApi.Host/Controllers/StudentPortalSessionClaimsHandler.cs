using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using ShikshaMitra.Middleware;
using ShikshaMitra.Security;
using ShikshaMitra.Students.Portal;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.OpenIddict;
using Volo.Abp.Security.Claims;

namespace ShikshaMitra.Controllers;

public sealed class StudentPortalSessionClaimsHandler(StudentAppAccessEnforcement access, ICurrentTenant tenant,
	IdentityUserManager users, UserSessionProof sessions, IHttpContextAccessor http, IOptions<IdentityOptions> identityOptions)
	: IAbpOpenIddictClaimsPrincipalHandler, ITransientDependency
{
	public async Task HandleAsync(AbpOpenIddictClaimsPrincipalHandlerContext context)
	{
		var principal = context.Principal;
		if (context.OpenIddictRequest.IsRefreshTokenGrantType())
			Middleware.MfaSessionProof.IncludeInAccessToken(principal);
		if (context.OpenIddictRequest.IsRefreshTokenGrantType() ||
			context.OpenIddictRequest.IsAuthorizationCodeGrantType() ||
			context.OpenIddictRequest.IsDeviceCodeGrantType())
			await sessions.ContinueAsync(principal, context.OpenIddictRequest.ClientId);
		var revision = principal.FindFirst(StudentAppAccessEnforcement.SessionClaim)?.Value;
		// An authorization request creates a new code. An exchange must carry the revision
		// from its authenticated code or refresh token and must never pick up the current one here.
		if (context.OpenIddictRequest.GrantType == null &&
			Guid.TryParse(principal.FindFirst(AbpClaimTypes.UserId)?.Value, out var userId))
		{
			Guid? school = Guid.TryParse(principal.FindFirst(AbpClaimTypes.TenantId)?.Value, out var tenantId) ? tenantId : null;
			using var scope = tenant.Change(school);
			var user = await users.FindByIdAsync(userId.ToString());
			if (user == null || user.TenantId != school || !user.IsActive)
				throw new InvalidOperationException("The authenticated account is not available.");
			var cookie = await http.HttpContext!.AuthenticateAsync(IdentityConstants.ApplicationScheme);
			if (!cookie.Succeeded || ApiCookieAuthentication.GetSessionDeadline(cookie.Properties) is not { } deadline ||
				cookie.Principal?.FindFirst(AbpClaimTypes.UserId)?.Value != principal.FindFirst(AbpClaimTypes.UserId)?.Value ||
				cookie.Principal?.FindFirst(AbpClaimTypes.TenantId)?.Value != principal.FindFirst(AbpClaimTypes.TenantId)?.Value)
				throw new InvalidOperationException("The browser session is no longer available.");
			var authenticatedStamp = cookie.Principal?.FindFirst(identityOptions.Value.ClaimsIdentity.SecurityStampClaimType)?.Value;
			await sessions.IssueBrowserAsync(principal, userId, school, user.SecurityStamp, authenticatedStamp,
				deadline, context.OpenIddictRequest.ClientId);
			if (school.HasValue) revision = await access.GetSessionRevisionAsync(userId);
		}
		ApplyRevision(principal, revision);
	}

	internal static void ApplyRevision(ClaimsPrincipal principal, string? revision)
	{
		if (revision == null) return;
		principal.SetClaim(StudentAppAccessEnforcement.SessionClaim, revision);
		principal.FindFirst(StudentAppAccessEnforcement.SessionClaim)?
			.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
	}
}
