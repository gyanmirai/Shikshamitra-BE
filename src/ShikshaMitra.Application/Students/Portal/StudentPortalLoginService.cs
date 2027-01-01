using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using ShikshaMitra.Security;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.Portal;

/// <summary>Portal-only login eligibility; does not change staff authentication rules.</summary>
[RemoteService(false)]
public class StudentPortalLoginService(IAuthenticationReader<IdentityUser> identities, StudentAppAccessEnforcement appAccess,
	IAuthenticationReader<StudentCredentialEmailRequest> credentialEmails, IAuthenticationReader<StudentPortalAccountLink> links)
	: ApplicationService, ITransientDependency
{
	public Task<bool> IsPortalUserAsync(IdentityUser user) => appAccess.IsPortalUserAsync(user);

	public static bool IsMobileIdentifier([NotNullWhen(true)] string? identifier) =>
		!string.IsNullOrWhiteSpace(identifier) && identifier.Trim().All(c => char.IsDigit(c) || c == '+');

	public async Task<string?> FindMobileUsernameAsync(string? identifier)
	{
		if (!CurrentTenant.Id.HasValue || !IsMobileIdentifier(identifier)) return null;
		var phone = identifier.Trim();
		var matches = await identities.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.PhoneNumber == phone);
		// Shared numbers never choose an arbitrary identity, including a staff identity.
		if (matches.Count != 1) return null;
		var user = matches[0];
		return user.IsActive && !string.IsNullOrWhiteSpace(user.Email) && await IsPortalUserAsync(user) ? user.UserName : null;
	}

	public Task<bool> CanAccessAsync(IdentityUser user) => appAccess.HasAvailableAssociationAsync(user);

	public async Task<bool> CanUseDeliveredTemporaryPasswordAsync(IdentityUser user)
	{
		var tenantId = CurrentTenant.Id;
		if (!tenantId.HasValue || user.TenantId != tenantId || !user.IsActive ||
			!user.ShouldChangePasswordOnNextLogin || string.IsNullOrWhiteSpace(user.Email) ||
			!await IsPortalUserAsync(user) || !await CanAccessAsync(user)) return false;

		var email = user.Email.Trim().ToUpperInvariant();
		var linkQuery = await links.GetQueryableAsync();
		var deliveries = await AsyncExecuter.ToListAsync(
			from delivery in await credentialEmails.GetQueryableAsync()
			join link in linkQuery on delivery.LinkId equals link.Id
			where delivery.TenantId == tenantId && link.TenantId == tenantId &&
				delivery.UserId == user.Id && link.UserId == user.Id &&
				delivery.StudentId == link.StudentId && delivery.AccountType == link.AccountType &&
				delivery.Status == "Sent" && delivery.SentAt.HasValue && delivery.Email.ToUpper() == email
			select delivery);

		// A later password replacement must not inherit an earlier credential delivery.
		return deliveries.Any(delivery => delivery.MatchesDeliveredTemporaryPassword(user.LastPasswordChangeTime));
	}
}
