using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.Emailing;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Security.Authenticator;

[Authorize, DisableAuditing, RemoteService(false)]
public class AuthenticatorEnrollmentAppService(
	IdentityUserManager users,
	IUserStore<IdentityUser> store,
	SignInManager<IdentityUser> signIn,
	IDataProtectionProvider protection,
	IEmailSender email,
	IdentitySecurityLogManager securityLog)
	: ShikshaMitraAppService, IAuthenticatorEnrollmentAppService
{
	private readonly ITimeLimitedDataProtector tickets = protection
		.CreateProtector("ShikshaMitra.Authenticator.Enrollment.v1").ToTimeLimitedDataProtector();

	[UnitOfWork(true)]
	public virtual async Task<AuthenticatorSetupDto> BeginAsync(BeginAuthenticatorInput input)
	{
		var user = await GetOwnerAsync();
		var replacing = await users.GetTwoFactorEnabledAsync(user);
		if (replacing && string.IsNullOrWhiteSpace(input.RecoveryCode)) return new() { AlreadyEnabled = true };
		if (!replacing && input.RecoveryCode != null) return new();
		if (replacing && !user.EmailConfirmed) return new();
		if (!(await signIn.CheckPasswordSignInAsync(user, input.Password, lockoutOnFailure: true)).Succeeded)
			return new();

		if (replacing)
		{
			if (!(await users.RedeemTwoFactorRecoveryCodeAsync(user, input.RecoveryCode!)).Succeeded)
			{
				(await users.AccessFailedAsync(user)).CheckErrors();
				return new();
			}

			var pending = users.GenerateNewAuthenticatorKey();
			return new()
			{
				SetupKey = pending,
				Ticket = tickets.Protect($"{Binding(user)}/{pending}", TimeSpan.FromMinutes(10))
			};
		}

		(await users.ResetAuthenticatorKeyAsync(user)).CheckErrors();
		var key = await users.GetAuthenticatorKeyAsync(user) ?? throw new InvalidOperationException();
		return new()
		{
			SetupKey = key,
			Ticket = tickets.Protect(Binding(user), TimeSpan.FromMinutes(10))
		};
	}

	[UnitOfWork(true)]
	public virtual async Task<AuthenticatorConfirmationDto> ConfirmAsync(ConfirmAuthenticatorInput input)
	{
		var user = await GetOwnerAsync();
		if (await users.IsLockedOutAsync(user)) return new();
		var replacing = await users.GetTwoFactorEnabledAsync(user);
		string? previous = null;
		try
		{
			var payload = tickets.Unprotect(input.Ticket);
			var binding = Binding(user);
			if (replacing)
			{
				if (!user.EmailConfirmed || !payload.StartsWith(binding + "/", StringComparison.Ordinal)) return new();
				previous = await users.GetAuthenticatorKeyAsync(user) ?? throw new InvalidOperationException();
				await SetKeyAsync(user, payload[(binding.Length + 1)..]);
			}
			else if (payload != binding) return new();
		}
		catch (CryptographicException)
		{
			return new();
		}

		if (!await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, input.Code))
		{
			if (previous != null) await SetKeyAsync(user, previous);
			(await users.AccessFailedAsync(user)).CheckErrors();
			return new();
		}

		(await users.ResetAccessFailedCountAsync(user)).CheckErrors();
		if (replacing) (await users.UpdateSecurityStampAsync(user)).CheckErrors();
		else (await users.SetTwoFactorEnabledAsync(user, true)).CheckErrors();
		var codes = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10))?.ToArray();
		if (codes is not { Length: 10 }) throw new InvalidOperationException();
		await securityLog.SaveAsync(new IdentitySecurityLogContext
		{
			Identity = "Identity",
			Action = replacing ? "AuthenticatorReplaced" : "AuthenticatorEnrolled"
		});
		if (replacing)
		{
			await email.QueueAsync(user.Email, "ShikshaMitra authenticator changed",
				"Your authenticator and recovery codes were replaced. If you did not make this change, contact your school or platform administrator immediately using a known phone number. Never share your verification codes.",
				isBodyHtml: false);
		}
		return new() { RecoveryCodes = codes };
	}

	private Task SetKeyAsync(IdentityUser user, string key) =>
		((IUserAuthenticatorKeyStore<IdentityUser>)store).SetAuthenticatorKeyAsync(user, key, default);

	private async Task<IdentityUser> GetOwnerAsync()
	{
		if (CurrentUser.TenantId != CurrentTenant.Id || CurrentUser.FindClaim(AbpClaimTypes.ImpersonatorUserId) != null)
			throw new AbpAuthorizationException();
		var user = await users.FindByIdAsync(CurrentUser.GetId().ToString());
		if (user == null || user.TenantId != CurrentTenant.Id || !user.IsActive || user.ShouldChangePasswordOnNextLogin)
			throw new AbpAuthorizationException();
		return user;
	}

	private static string Binding(IdentityUser user) =>
		$"{user.TenantId:N}/{user.Id:N}/{user.SecurityStamp}";
}
