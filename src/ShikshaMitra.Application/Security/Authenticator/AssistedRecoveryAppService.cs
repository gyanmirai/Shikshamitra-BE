using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using ShikshaMitra.HR.Employees.PersonalInfo;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Emailing;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Security.Authenticator;

[DisableAuditing, RemoteService(false)]
public class AssistedRecoveryAppService(
	IdentityUserManager users, IUserStore<IdentityUser> store, IDataProtectionProvider protection,
	EmployeeCredentialRevoker credentials, IEmailSender email, IdentitySecurityLogManager securityLog)
	: ShikshaMitraAppService, IAssistedRecoveryAppService
{
	private sealed record Recovery(Guid? School, Guid User, Guid Case, Guid Operator,
		string OperatorStamp, string Stamp, string Address, string? PendingKey = null);

	private readonly ITimeLimitedDataProtector review = Create(protection, "Review");
	private readonly ITimeLimitedDataProtector owner = Create(protection, "Owner");
	private readonly ITimeLimitedDataProtector setup = Create(protection, "Setup");

	[Authorize(IdentityPermissions.Users.Update), UnitOfWork(true)]
	public virtual async Task<RecoveryReviewDto> RequestAsync(RecoveryRequestInput input)
	{
		var actor = await VerifyOperatorAsync(input);
		if (actor == null) return new();
		var user = await SuspendedAsync(input.UserId);
		if (user == null) return new();

		await InvalidateSessionsAsync(user);
		await RecordAsync("Requested", input.CaseId);
		var request = new Recovery(CurrentTenant.Id, user.Id, input.CaseId, actor.Id,
			actor.SecurityStamp, user.SecurityStamp, user.Email);
		return new() { Ticket = Protect(review, request, 20) };
	}

	[Authorize(IdentityPermissions.Users.Update), UnitOfWork(true)]
	public virtual async Task<bool> DecideAsync(RecoveryDecisionInput input)
	{
		var request = Read(review, input.Ticket);
		if (request == null || request.Case != input.CaseId || request.User != input.UserId ||
			request.Operator == CurrentUser.Id || input.Approve == null) return false;
		if (await VerifyOperatorAsync(input) == null) return false;
		var initiator = await AdministratorAsync(request.Operator);
		if (initiator == null || initiator.SecurityStamp != request.OperatorStamp) return false;
		var user = await ResolveAsync(request);
		if (user == null) return false;

		await InvalidateSessionsAsync(user);
		if (input.Approve != true)
		{
			await RecordAsync("Denied", request.Case);
			return true;
		}

		(await users.ResetAuthenticatorKeyAsync(user)).CheckErrors();
		if ((await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 0)) == null)
			throw new InvalidOperationException();
		var ticket = Protect(owner, request with { Stamp = user.SecurityStamp }, 15);
		await RecordAsync("Approved", request.Case);
		await email.SendAsync(user.Email, "ShikshaMitra authenticator recovery",
			"Your school or platform administrators approved an authenticator replacement. " +
			"Enter this ticket only in the official recovery form within 15 minutes. Never share it with support. " +
			"If you did not request this, contact your administrator immediately.\n\n" + ticket, isBodyHtml: false);
		return true;
	}

	[AllowAnonymous, UnitOfWork(true)]
	public virtual async Task<AuthenticatorSetupDto> BeginAsync(RecoveryOwnerInput input)
	{
		var request = Read(owner, input.Ticket);
		if (request == null) return new();
		var user = await ResolveAsync(request);
		if (user == null) return new();
		if (!await users.CheckPasswordAsync(user, input.Password))
		{
			(await users.AccessFailedAsync(user)).CheckErrors();
			return new();
		}

		(await users.UpdateSecurityStampAsync(user)).CheckErrors();
		var key = users.GenerateNewAuthenticatorKey();
		return new()
		{
			SetupKey = key,
			Ticket = Protect(setup, request with { Stamp = user.SecurityStamp, PendingKey = key }, 10)
		};
	}

	[AllowAnonymous, UnitOfWork(true)]
	public virtual async Task<AuthenticatorConfirmationDto> ConfirmAsync(ConfirmAuthenticatorInput input)
	{
		var request = Read(setup, input.Ticket);
		if (request?.PendingKey == null) return new();
		var user = await ResolveAsync(request);
		if (user == null) return new();
		var keys = (IUserAuthenticatorKeyStore<IdentityUser>)store;
		var previous = await users.GetAuthenticatorKeyAsync(user) ?? throw new InvalidOperationException();
		await keys.SetAuthenticatorKeyAsync(user, request.PendingKey, default);
		if (!await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, input.Code))
		{
			await keys.SetAuthenticatorKeyAsync(user, previous, default);
			(await users.AccessFailedAsync(user)).CheckErrors();
			return new();
		}

		(await users.ResetAccessFailedCountAsync(user)).CheckErrors();
		await InvalidateSessionsAsync(user);
		var codes = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10))?.ToArray();
		if (codes is not { Length: 10 }) throw new InvalidOperationException();
		await RecordAsync("Completed", request.Case);
		await email.QueueAsync(user.Email, "ShikshaMitra authenticator replaced",
			"Your new authenticator is registered. Your login remains suspended. Contact your administrator using a known number to confirm the change.",
			isBodyHtml: false);
		return new() { RecoveryCodes = codes };
	}

	private async Task<IdentityUser?> VerifyOperatorAsync(RecoveryRequestInput input)
	{
		if (input.CaseId == Guid.Empty || input.UserId == Guid.Empty || CurrentUser.Id == input.UserId ||
			CurrentUser.TenantId != CurrentTenant.Id || CurrentUser.FindClaim(AbpClaimTypes.ImpersonatorUserId) != null)
			return null;
		var actor = await AdministratorAsync(CurrentUser.GetId());
		if (actor == null) return null;
		if (await users.VerifyTwoFactorTokenAsync(actor, TokenOptions.DefaultAuthenticatorProvider, input.TwoFactorCode))
			return actor;
		(await users.AccessFailedAsync(actor)).CheckErrors();
		return null;
	}

	private async Task<IdentityUser?> AdministratorAsync(Guid id)
	{
		var actor = await users.FindByIdAsync(id.ToString());
		return await EnrolledAdministrator.IsEligibleAsync(users, actor, CurrentTenant.Id) ? actor : null;
	}

	private async Task<IdentityUser?> SuspendedAsync(Guid id)
	{
		var user = await users.FindByIdAsync(id.ToString());
		return user is { IsActive: false, TwoFactorEnabled: true, EmailConfirmed: true, LockoutEnabled: true }
			&& user.TenantId == CurrentTenant.Id && !await users.IsLockedOutAsync(user)
			&& await users.HasPasswordAsync(user) ? user : null;
	}

	private async Task<IdentityUser?> ResolveAsync(Recovery request)
	{
		var user = await SuspendedAsync(request.User);
		return user != null && user.SecurityStamp == request.Stamp && user.Email == request.Address ? user : null;
	}

	private async Task InvalidateSessionsAsync(IdentityUser user)
	{
		(await users.UpdateSecurityStampAsync(user)).CheckErrors();
		await credentials.RevokeAsync(user.Id, "Security:RecoveryRevocationFailed");
	}

	private Task RecordAsync(string action, Guid caseId) =>
		securityLog.SaveAsync(new IdentitySecurityLogContext
		{
			Identity = "Identity", Action = $"Recovery{action}-{caseId:N}"
		});

	private static ITimeLimitedDataProtector Create(IDataProtectionProvider provider, string stage) =>
		provider.CreateProtector("ShikshaMitra.AssistedRecovery.v1", stage).ToTimeLimitedDataProtector();

	private static string Protect(ITimeLimitedDataProtector protector, Recovery request, int minutes) =>
		protector.Protect(JsonSerializer.Serialize(request), TimeSpan.FromMinutes(minutes));

	private Recovery? Read(ITimeLimitedDataProtector protector, string ticket)
	{
		try
		{
			var request = JsonSerializer.Deserialize<Recovery>(protector.Unprotect(ticket));
			return request?.School == CurrentTenant.Id ? request : null;
		}
		catch (CryptographicException) { return null; }
		catch (FormatException) { return null; }
	}
}
