using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Threading;

namespace ShikshaMitra.TenantSettings.InitialSetup;

[RemoteService(false)]
public class InitialSetupStructureReader(IInitialSetupQuery query, ICancellationTokenProvider cancellation) : ShikshaMitraAppService
{
	public Guid RequireTenant()
	{
		if (!CurrentUser.IsAuthenticated || CurrentUser.Id == null || CurrentUser.TenantId == null ||
			CurrentTenant.Id != CurrentUser.TenantId) throw new AbpAuthorizationException();
		return CurrentUser.TenantId.Value;
	}

	public async Task<bool> CanManageAsync() =>
		await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.InstituteSetup.BasicInformation.Edit) &&
		await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.InstituteSetup.AcademicSetup.Add);

	public Task<bool> IsCompletedAsync() => query.IsCompletedAsync(RequireTenant(), cancellation.Token);

	public Task<bool> IsReadyAsync(Guid tenantId, Guid? yearId = null, Guid? divisionId = null)
	{
		if (RequireTenant() != tenantId) throw new AbpAuthorizationException();
		return query.IsReadyAsync(tenantId, yearId, divisionId, cancellation.Token);
	}
}
