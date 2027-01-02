using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.HostTenants;
using ShikshaMitra.Middleware;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;
using Volo.Abp.OpenIddict.Controllers;

namespace ShikshaMitra.Controllers;

[Dependency(ReplaceServices = true)]
[ExposeServices(typeof(TokenController), IncludeSelf = true)]
public class StudentPortalTokenController : TokenController
{
	private Guid? verifiedTemporaryUserId;
	private StudentPortalLoginService PortalLogin => LazyServiceProvider.LazyGetRequiredService<StudentPortalLoginService>();
	private TenantActivityChecker TenantActivity => LazyServiceProvider.LazyGetRequiredService<TenantActivityChecker>();
	private bool AuthenticatorLoginPaused => LazyServiceProvider.LazyGetRequiredService<IConfiguration>()
		.GetValue("Security:PauseAuthenticatorLogin", false);

	protected override Task UpdateUserLastSignInTimeAsync(IdentityUser user) =>
		LazyServiceProvider.LazyGetRequiredService<LastSignInWriter>().RecordAsync(user.Id, DateTimeOffset.UtcNow);

	protected override async Task ReplaceEmailToUsernameOfInputIfNeeds(OpenIddictRequest request)
	{
		await base.ReplaceEmailToUsernameOfInputIfNeeds(request);
		var suppliedUsername = request.Username;
		// ABP looks up the resolved username next. Only a possible mobile alias
		// needs an earlier lookup to give an exact username precedence.
		if (!StudentPortalLoginService.IsMobileIdentifier(suppliedUsername) ||
			await UserManager.FindByNameAsync(suppliedUsername) != null) return;
		var username = await PortalLogin.FindMobileUsernameAsync(suppliedUsername);
		if (username != null) request.Username = username;
	}

	protected override async Task<IActionResult> HandleShouldChangePasswordOnNextLoginAsync(OpenIddictRequest request, IdentityUser user, string currentPassword)
	{
		var isPortalUser = await PortalLogin.IsPortalUserAsync(user);
		if (!await TenantActivity.IsActiveAsync(user.TenantId)) return DenyInactiveTenant();
		if (!user.IsActive || await UserManager.IsLockedOutAsync(user) || (isPortalUser && !await PortalLogin.CanAccessAsync(user))) return Deny();
		if (!await UserManager.CheckPasswordAsync(user, currentPassword))
		{
			await UserManager.AccessFailedAsync(user);
			return Deny();
		}
		await UserManager.ResetAccessFailedCountAsync(user);
		if (isPortalUser && !user.EmailConfirmed && !await PortalLogin.CanUseDeliveredTemporaryPasswordAsync(user))
			return await base.HandleConfirmUserAsync(request, user);
		if (!isPortalUser) return Forbid(new AuthenticationProperties(new Dictionary<string, string?>
		{
			[OpenIddictServerAspNetCoreConstants.Properties.Error] = OpenIddictConstants.Errors.InvalidGrant,
			[OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "PASSWORD_CHANGE_REQUIRED"
		}), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
		verifiedTemporaryUserId = user.Id;
		return await base.HandleChangePasswordAsync(request, user, currentPassword, ChangePasswordType.ShouldChangePasswordOnNextLogin);
	}

	protected override async Task<IActionResult> HandleConfirmUserAsync(OpenIddictRequest request, IdentityUser user)
	{
		if (verifiedTemporaryUserId != user.Id && request.IsPasswordGrantType() && !user.EmailConfirmed && user.ShouldChangePasswordOnNextLogin &&
			await PortalLogin.IsPortalUserAsync(user))
			return await HandleShouldChangePasswordOnNextLoginAsync(request, user, request.Password!);
		return await base.HandleConfirmUserAsync(request, user);
	}

	protected override async Task<IActionResult> HandleTwoFactorLoginAsync(OpenIddictRequest request, IdentityUser user)
	{
		var result = await base.HandleTwoFactorLoginAsync(request, user);
		if (result is SignInResult signIn)
			LazyServiceProvider.LazyGetRequiredService<MfaSessionProof>()
				.Issue(signIn.Principal, user.Id, user.TenantId, user.SecurityStamp);
		return result;
	}

	protected override Task<bool> IsTfaEnabledAsync(IdentityUser user)
	{
		var request = HttpContext.GetOpenIddictServerRequest();
		if (AuthenticatorLoginPaused && request?.IsPasswordGrantType() == true &&
			string.IsNullOrEmpty(request.GetParameter("TwoFactorProvider")?.ToString()) &&
			string.IsNullOrEmpty(request.GetParameter("TwoFactorCode")?.ToString()) &&
			string.IsNullOrEmpty(request.GetParameter("RecoveryCode")?.ToString()))
			return Task.FromResult(false);
		return base.IsTfaEnabledAsync(user);
	}

	protected override async Task<IActionResult> SetSuccessResultAsync(OpenIddictRequest request, IdentityUser user)
	{
		if (!await TenantActivity.IsActiveAsync(user.TenantId)) return DenyInactiveTenant();
		if (!await PortalLogin.IsPortalUserAsync(user)) return await WithSessionProofAsync(await base.SetSuccessResultAsync(request, user), user, request.ClientId);
		var revision = StudentAppAccessEnforcement.GetSessionRevision(user);
		if (!await PortalLogin.CanAccessAsync(user) || user.ShouldChangePasswordOnNextLogin) return Deny();
		if (!user.EmailConfirmed && verifiedTemporaryUserId == user.Id)
		{
			// Reached only after ABP validated the change token and changed the password.
			user.SetEmailConfirmed(true);
			if (!(await UserManager.UpdateAsync(user)).Succeeded) return Deny();
		}
		if (!user.EmailConfirmed) return Deny();
		if (verifiedTemporaryUserId == user.Id && !await base.PreSignInCheckAsync(user)) return Deny();
		if (verifiedTemporaryUserId == user.Id && await IsTfaEnabledAsync(user))
		{
			verifiedTemporaryUserId = null;
			return await HandleTwoFactorLoginAsync(request, user);
		}
		var result = await base.SetSuccessResultAsync(request, user);
		if (result is SignInResult signIn) StudentPortalSessionClaimsHandler.ApplyRevision(signIn.Principal, revision);
		return await WithSessionProofAsync(result, user, request.ClientId);
	}

	private async Task<IActionResult> WithSessionProofAsync(IActionResult result, IdentityUser user, string? clientId)
	{
		if (result is SignInResult signIn)
			await LazyServiceProvider.LazyGetRequiredService<UserSessionProof>()
				.IssueAsync(signIn.Principal, user.Id, user.TenantId, user.SecurityStamp, clientId);
		return result;
	}

	protected override async Task<bool> PreSignInCheckAsync(IdentityUser user)
	{
		if (!await TenantActivity.IsActiveAsync(user.TenantId)) return false;
		if (!await base.PreSignInCheckAsync(user)) return false;
		var request = HttpContext.GetOpenIddictServerRequest();
		if (request?.IsRefreshTokenGrantType() == true || request?.IsAuthorizationCodeGrantType() == true || request?.IsDeviceCodeGrantType() == true)
		{
			var prior = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			if (prior.Principal == null || !LazyServiceProvider.LazyGetRequiredService<UserSessionProof>()
				.IsVerified(prior.Principal, user.Id, user.TenantId, user.SecurityStamp)) return false;
			if (!AuthenticatorLoginPaused && user.TwoFactorEnabled && request?.IsRefreshTokenGrantType() == true &&
				!LazyServiceProvider.LazyGetRequiredService<MfaSessionProof>()
					.IsVerified(prior.Principal, user.Id, user.TenantId, user.SecurityStamp)) return false;
		}
		if (!await PortalLogin.IsPortalUserAsync(user)) return true;
		if (!user.EmailConfirmed || !await PortalLogin.CanAccessAsync(user)) return false;
		// Password grants have no previous session. ABP validates the password and
		// runs the protected temporary-password change before issuing a new token.
		if (HttpContext.GetOpenIddictServerRequest()?.IsPasswordGrantType() == true) return true;
		if (user.ShouldChangePasswordOnNextLogin) return false;

		var result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
		return result.Principal?.FindFirst(StudentAppAccessEnforcement.SessionClaim)?.Value ==
			StudentAppAccessEnforcement.GetSessionRevision(user);
	}

	private ForbidResult Deny() => Forbid(new AuthenticationProperties(new Dictionary<string, string?>
	{
		[OpenIddictServerAspNetCoreConstants.Properties.Error] = OpenIddictConstants.Errors.InvalidGrant,
		[OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "Invalid username or password, or portal access is unavailable."
	}), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);

	private ForbidResult DenyInactiveTenant() => Forbid(new AuthenticationProperties(new Dictionary<string, string?>
	{
		[OpenIddictServerAspNetCoreConstants.Properties.Error] = OpenIddictConstants.Errors.InvalidGrant,
		[OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "This school is inactive. Contact the platform administrator."
	}), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
}
