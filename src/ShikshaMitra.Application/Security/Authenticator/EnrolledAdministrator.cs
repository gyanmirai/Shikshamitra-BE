using System;
using System.Threading.Tasks;
using ShikshaMitra.Security.Permissions;
using Volo.Abp.Identity;

namespace ShikshaMitra.Security.Authenticator;

internal static class EnrolledAdministrator
{
	internal static async Task<bool> IsEligibleAsync(IdentityUserManager users, IdentityUser? actor, Guid? tenantId) =>
		actor is { IsActive: true, TwoFactorEnabled: true, LockoutEnabled: true, ShouldChangePasswordOnNextLogin: false }
		&& actor.TenantId == tenantId && !await users.IsLockedOutAsync(actor)
		&& await users.IsInRoleAsync(actor, AdminPermissionAccess.RoleName);
}
