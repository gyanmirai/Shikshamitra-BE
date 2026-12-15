using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;

namespace ShikshaMitra.Security.Permissions;

public class AdminPermissionAccess(IUserScopeResolutionRepository identities, IUnitOfWorkManager units, ICurrentTenant tenant) : ITransientDependency
{
	public const string RoleName = "admin";
	private const string ActiveRoleSnapshotKey = "ShikshaMitra.Security.Permission.ActiveRoleSnapshot";

	public async Task<bool> IsAdminAsync(Guid userId) =>
		(await GetRolesAsync(userId))?.Contains(RoleName, StringComparer.OrdinalIgnoreCase) == true;

	public async Task<List<string>?> GetRolesAsync(Guid userId)
	{
		if (units.Current?.Items.TryGetValue(ActiveRoleSnapshotKey, out var value) == true &&
			value is ActiveRoleSnapshot snapshot && snapshot.TenantId == tenant.Id &&
			snapshot.Roles.TryGetValue(userId, out var selectedRoles))
			return selectedRoles;

		using var owned = units.Current == null ? units.Begin(requiresNew: true, isTransactional: false) : null;
		var roles = await identities.GetRoleNamesAsync(userId);
		if (owned != null) await owned.CompleteAsync();
		return roles;
	}

	internal async Task<TResult> WithActiveRoleSnapshotAsync<TResult>(IReadOnlyCollection<Guid> userIds,
		Func<IReadOnlyDictionary<Guid, List<string>>, Task<TResult>> evaluate)
	{
		using var owned = units.Current == null ? units.Begin(requiresNew: true, isTransactional: false) : null;
		var items = (owned ?? units.Current)!.Items;
		var tenantId = tenant.Id;
		var roles = await identities.GetActiveRoleNamesByUserIdsAsync(userIds);
		var hadPrevious = items.TryGetValue(ActiveRoleSnapshotKey, out var previous);
		items[ActiveRoleSnapshotKey] = new ActiveRoleSnapshot(tenantId, roles);
		TResult result;
		try
		{
			result = await evaluate(roles);
		}
		finally
		{
			if (hadPrevious) items[ActiveRoleSnapshotKey] = previous!;
			else items.Remove(ActiveRoleSnapshotKey);
		}
		if (owned != null) await owned.CompleteAsync();
		return result;
	}

	public Task<bool> IsAdminAsync(ClaimsPrincipal? principal) =>
		TryGetUserId(principal, out var userId) ? IsAdminAsync(userId) : Task.FromResult(false);

	public static bool TryGetUserId(ClaimsPrincipal? principal, out Guid userId) =>
		Guid.TryParse(principal?.FindFirst(AbpClaimTypes.UserId)?.Value ??
			principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value, out userId);

	private sealed record ActiveRoleSnapshot(Guid? TenantId, IReadOnlyDictionary<Guid, List<string>> Roles);
}
