using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using ShikshaMitra.HR.Employees.PersonalInfo;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Security.Sessions;

[Authorize, DisableAuditing, RemoteService(false)]
public class UserSessionAppService(IdentityUserManager users, EmployeeCredentialRevoker credentials,
	SignInManager<IdentityUser> signIn, IdentitySecurityLogManager securityLog) : ShikshaMitraAppService, IUserSessionAppService
{
	[UnitOfWork(true)]
	public virtual async Task<bool> RevokeAllAsync(RevokeUserSessionsInput input)
	{
		if (CurrentUser.TenantId != CurrentTenant.Id || CurrentUser.FindClaim(AbpClaimTypes.ImpersonatorUserId) != null)
			throw new AbpAuthorizationException();

		var user = await users.FindByIdAsync(CurrentUser.GetId().ToString());
		if (user == null || user.TenantId != CurrentTenant.Id || !user.IsActive)
			throw new AbpAuthorizationException();
		if (!(await signIn.CheckPasswordSignInAsync(user, input.Password, lockoutOnFailure: true)).Succeeded)
			return false;

		(await users.UpdateSecurityStampAsync(user)).CheckErrors();
		await credentials.RevokeAsync(user.Id, "Security:SessionRevocationFailed");
		await securityLog.SaveAsync(new IdentitySecurityLogContext
		{
			Identity = "Identity",
			Action = "AllSessionsRevoked"
		});
		return true;
	}
}
