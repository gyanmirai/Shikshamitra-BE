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
	// Delivery history and settings require school-wide access even when filtered.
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
