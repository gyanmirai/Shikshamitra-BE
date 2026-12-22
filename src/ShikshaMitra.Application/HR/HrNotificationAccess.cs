using System;
using System.Threading.Tasks;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.HR;

public class HrNotificationAccess(ICurrentTenant tenant, ICurrentUser user, HrUserScopeAccessService userScopes)
	: ITransientDependency
{
	// History and delivery settings are school-wide and carry no employee or academic scope key.
	public async Task<Guid> RequireSchoolAsync()
	{
		if (tenant.Id is not Guid tenantId || user.Id is not Guid userId)
			throw new AbpAuthorizationException();

		var scope = await userScopes.GetUserScopeAsync(userId);
		if (scope.TenantId != tenantId || !HrUserScopeAccess.HasHrWideAccess(scope))
			throw new AbpAuthorizationException();

		return tenantId;
	}
}
