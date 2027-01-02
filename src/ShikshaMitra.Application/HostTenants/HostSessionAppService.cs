using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.Authenticator;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Volo.Abp.Users;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SimpleStateChecking;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.TenantManagement;
using ShikshaMitra.TenantSettings.InitialSetup;
using SetupPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.InstituteSetup;

namespace ShikshaMitra.HostTenants;

[Authorize, RemoteService(false)]
public class HostSessionAppService(InitialSetupStructureReader setup,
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
				var isAdmin = roles.Contains(AdminPermissionAccess.RoleName, StringComparer.OrdinalIgnoreCase);
				var permissions = await ReadPermissionsAsync(userId, isAdmin);
				var result = await ReadSchoolAsync(permissions);
				result.CanManageSchoolDiagnostics = isAdmin && CurrentUser.FindClaim(AbpClaimTypes.ImpersonatorUserId) == null &&
					permissions.Any(p => p.Name == HostTenantConsts.ManageSupport && p.IsGranted);
				return result;
			});
		}
		var host = await LazyServiceProvider.LazyGetRequiredService<HostIdentityGuard>().CheckAsync();
		return new HostSessionContextDto
		{
			AccountMode = "host",
			CanRecoverHostAccounts = CurrentUser.FindClaim(AbpClaimTypes.ImpersonatorUserId) == null &&
				await AuthorizationService.IsGrantedAsync(IdentityPermissions.Users.Update) &&
				await EnrolledAdministrator.IsEligibleAsync(LazyServiceProvider.LazyGetRequiredService<IdentityUserManager>(), host, null),
			CanRequestSchoolDiagnostics = host.TwoFactorEnabled && !host.ShouldChangePasswordOnNextLogin &&
				CurrentUser.FindClaim(AbpClaimTypes.ImpersonatorUserId) == null &&
				await AuthorizationService.IsGrantedAsync(HostTenantConsts.SupportDiagnostics),
			CanViewTenants = await AuthorizationService.IsGrantedAsync(TenantManagementPermissions.Tenants.Default),
			CanCreateTenants = await AuthorizationService.IsGrantedAsync(TenantManagementPermissions.Tenants.Create),
			CanUpdateTenants = await AuthorizationService.IsGrantedAsync(TenantManagementPermissions.Tenants.Update),
			CanManageTenantStatus = await AuthorizationService.IsGrantedAsync(HostTenantConsts.ManageStatusPermission)
		};
	}

	private async Task<HostSessionContextDto> ReadSchoolAsync(IReadOnlyList<SessionPermissionDto>? permissions = null)
	{
		// A full session already evaluates both setup actions with current membership and denials.
		// Keep the independent checks for callers that do not request the catalogue.
		return new HostSessionContextDto
		{
			AccountMode = "tenant",
			TenantId = CurrentUser.TenantId,
			SetupCompleted = await setup.IsCompletedAsync(),
			Permissions = permissions,
			CanManageSetup = permissions == null ? await setup.CanManageAsync() :
				permissions.Any(p => p.Name == SetupPermissions.BasicInformation.Edit && p.IsGranted) &&
				permissions.Any(p => p.Name == SetupPermissions.AcademicSetup.Add && p.IsGranted)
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

		// A built-in admin can have just one permission outside the role provider.
		// Only a positive provider grant can be reduced by a user denial.
		if (names.Length == 1)
		{
			var granted = await checker.IsGrantedAsync(names[0]) && !(await denies.GetDeniedAsync(userId)).Contains(names[0]);
			return entries.Select(entry => new SessionPermissionDto(entry.Name, entry.Admin || granted, entry.Admin)).ToArray();
		}

		var denied = await denies.GetDeniedAsync(userId);
		var effective = (await checker.IsGrantedAsync(names)).Result;
		return entries.Select(entry => new SessionPermissionDto(entry.Name,
			entry.Admin || (!denied.Contains(entry.Name) && effective[entry.Name] == PermissionGrantResult.Granted),
			entry.Admin)).ToArray();
	}
}
