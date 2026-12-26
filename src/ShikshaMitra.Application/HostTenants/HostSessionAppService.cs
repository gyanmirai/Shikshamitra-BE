using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.Permissions;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SimpleStateChecking;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.TenantManagement;
using ShikshaMitra.TenantSettings.InitialSetup;

namespace ShikshaMitra.HostTenants;

[Authorize, RemoteService(false)]
public class HostSessionAppService(HostIdentityGuard guard, InitialSetupStatusReader setup,
	AdminPermissionAccess admins, IPermissionDefinitionManager definitions,
	ISimpleStateCheckerManager<PermissionDefinition> states, IPermissionChecker checker, IUserPermissionDenyStore denies) : ShikshaMitraAppService, IHostSessionAppService
{
	public async Task<HostSessionContextDto> GetAsync(bool includePermissions = false)
	{
		if (!CurrentUser.IsAuthenticated || CurrentUser.Id == null) throw new AbpAuthorizationException();
		if (CurrentUser.TenantId.HasValue)
		{
			if (CurrentTenant.Id != CurrentUser.TenantId) throw new AbpAuthorizationException();
			if (!includePermissions) return await ReadSchoolAsync();
			var userId = CurrentUser.Id.Value;
			return await admins.WithActiveRoleSnapshotAsync([userId], async memberships =>
			{
				if (!memberships.TryGetValue(userId, out var roles)) throw new AbpAuthorizationException();
				var result = await ReadSchoolAsync();
				var isAdmin = roles.Contains(AdminPermissionAccess.RoleName, StringComparer.OrdinalIgnoreCase);
				result.Permissions = await ReadPermissionsAsync(userId, isAdmin);
				return result;
			});
		}
		await guard.CheckAsync();
		return new HostSessionContextDto
		{
			AccountMode = "host",
			CanViewTenants = await AuthorizationService.IsGrantedAsync(TenantManagementPermissions.Tenants.Default),
			CanCreateTenants = await AuthorizationService.IsGrantedAsync(TenantManagementPermissions.Tenants.Create),
			CanUpdateTenants = await AuthorizationService.IsGrantedAsync(TenantManagementPermissions.Tenants.Update),
			CanManageTenantStatus = await AuthorizationService.IsGrantedAsync(HostTenantConsts.ManageStatusPermission)
		};
	}

	private async Task<HostSessionContextDto> ReadSchoolAsync()
	{
		var progress = await setup.ReadAsync();
		return new HostSessionContextDto
		{
			AccountMode = "tenant", TenantId = CurrentUser.TenantId,
			SetupCompleted = progress.CompletedAt.HasValue, CanManageSetup = await setup.CanManageAsync()
		};
	}

	private async Task<IReadOnlyList<SessionPermissionDto>> ReadPermissionsAsync(Guid userId, bool isAdmin)
	{
		var groups = await EnabledPermissionCatalogue.ReadAsync(definitions, states, CurrentTenant.GetMultiTenancySide());
		var entries = groups.SelectMany(group => group.Permissions)
			.Select(p => (p.Name, Admin: EnabledPermissionCatalogue.GrantedByAdmin(isAdmin, p.Providers))).ToArray();
		// Only permissions outside the built-in role need the effective grant and denial checks.
		var names = entries.Where(entry => !entry.Admin).Select(entry => entry.Name).ToArray();
		if (names.Length == 0) return entries.Select(entry => new SessionPermissionDto(entry.Name, true, true)).ToArray();

		var denied = await denies.GetDeniedAsync(userId);
		var effective = (await checker.IsGrantedAsync(names)).Result;
		return entries.Select(entry => new SessionPermissionDto(entry.Name,
			entry.Admin || (!denied.Contains(entry.Name) && effective[entry.Name] == PermissionGrantResult.Granted),
			entry.Admin)).ToArray();
	}
}
