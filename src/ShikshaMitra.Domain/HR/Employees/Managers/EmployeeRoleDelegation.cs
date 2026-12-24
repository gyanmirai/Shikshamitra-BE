using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;
using Volo.Abp.Identity;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Employees;

// Staff onboarding approval describes eligibility. Delegation additionally depends on the acting user.
public class EmployeeRoleDelegation(
	IRepository<PermissionGrant, Guid> grants,
	IPermissionChecker permissions,
	IOptions<UserScopeOptions> options,
	ICurrentUser user) : DomainService
{
	public async Task<HashSet<Guid>> AllowedIdsAsync(IEnumerable<IdentityRole> roles)
	{
		var candidates = roles.Where(x => x.TenantId == CurrentTenant.Id &&
			EmployeeRoleEligibility.IsOnboardingAssignable(x) &&
			!options.Value.AdminRoles.Contains(x.Name.Trim(), StringComparer.OrdinalIgnoreCase)).ToList();
		var names = candidates.Select(x => x.Name).Distinct().ToArray();
		if (names.Length == 0) return [];
		var tenantId = CurrentTenant.Id;
		var delegated = await grants.GetListAsync(x => x.TenantId == tenantId && x.ProviderName == "R" &&
			Enumerable.Contains(names, x.ProviderKey), includeDetails: false);
		var actions = delegated.Select(x => x.Name).Distinct(StringComparer.Ordinal).ToArray();
		if (actions.Length == 0) return candidates.Select(x => x.Id).ToHashSet();

		var effective = await permissions.IsGrantedAsync(actions);
		var denied = delegated.Where(x => !effective.Result.TryGetValue(x.Name, out var result) ||
			result != PermissionGrantResult.Granted).Select(x => x.ProviderKey).ToHashSet(StringComparer.Ordinal);
		return candidates.Where(x => !denied.Contains(x.Name)).Select(x => x.Id).ToHashSet();
	}

	public async Task EnsureAllowedAsync(IdentityRole role)
	{
		if (!(await AllowedIdsAsync([role])).Contains(role.Id)) throw new AbpAuthorizationException();
	}

	public async Task EnsureChangeAllowedAsync(Guid? targetId)
	{
		if (user.Id == null || targetId == user.Id || !await permissions.IsGrantedAsync(IdentityPermissions.Users.Update))
			throw new AbpAuthorizationException();
	}
}
