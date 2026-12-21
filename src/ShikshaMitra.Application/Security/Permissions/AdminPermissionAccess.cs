using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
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
	private static readonly AsyncLocal<ActiveRoleSnapshot?> ActiveRoles = new();

	public async Task<bool> IsAdminAsync(Guid userId) =>
		(await GetRolesAsync(userId))?.Contains(RoleName, StringComparer.OrdinalIgnoreCase) == true;

	// Denial precedence and the role provider must see the same database membership.
	// Reuse a surrounding batch snapshot, otherwise restore the previous state after this check.
	internal Task<TResult> WithPermissionRolesAsync<TResult>(Guid? userId, Func<Task<TResult>> evaluate)
	{
		if (!userId.HasValue || TryGetCurrentRoles(userId.Value, out _)) return evaluate();
		return WithActiveRoleSnapshotAsync([userId.Value], _ => evaluate());
	}

	private bool TryGetCurrentRoles(Guid userId, out List<string>? roles)
	{
		roles = null;
		return ActiveRoles.Value is { Expired: false } snapshot &&
			snapshot.UnitId == units.Current?.Id && snapshot.TenantId == tenant.Id &&
			(snapshot.Roles.TryGetValue(userId, out roles) || snapshot.SingleUserId == userId);
	}

	public async Task<List<string>?> GetRolesAsync(Guid userId)
	{
		if (TryGetCurrentRoles(userId, out var selectedRoles)) return selectedRoles;

		using var owned = units.Current == null ? units.Begin(requiresNew: true, isTransactional: false) : null;
		var roles = await identities.GetRoleNamesAsync(userId);
		if (owned != null) await owned.CompleteAsync();
		return roles;
	}

	internal async Task<TResult> WithActiveRoleSnapshotAsync<TResult>(IReadOnlyCollection<Guid> userIds,
		Func<IReadOnlyDictionary<Guid, List<string>>, Task<TResult>> evaluate)
	{
		using var owned = units.Current == null ? units.Begin(requiresNew: true, isTransactional: false) : null;
		var unitId = (owned ?? units.Current)!.Id;
		var tenantId = tenant.Id;
		var roles = await identities.GetActiveRoleNamesByUserIdsAsync(userIds);
		// Sibling evaluations can finish out of order within one unit of work.
		var previous = ActiveRoles.Value;
		var snapshot = new ActiveRoleSnapshot(unitId, tenantId, roles, userIds.Count == 1 ? userIds.First() : null);
		ActiveRoles.Value = snapshot;
		TResult result;
		try
		{
			result = await evaluate(roles);
		}
		finally
		{
			snapshot.Expired = true; // Also invalidate copies captured by child tasks.
			ActiveRoles.Value = previous;
		}
		if (owned != null) await owned.CompleteAsync();
		return result;
	}

	public Task<bool> IsAdminAsync(ClaimsPrincipal? principal) =>
		TryGetUserId(principal, out var userId) ? IsAdminAsync(userId) : Task.FromResult(false);

	public static bool TryGetUserId(ClaimsPrincipal? principal, out Guid userId) =>
		Guid.TryParse(principal?.FindFirst(AbpClaimTypes.UserId)?.Value ??
			principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value, out userId);

	private sealed record ActiveRoleSnapshot(Guid UnitId, Guid? TenantId, IReadOnlyDictionary<Guid, List<string>> Roles, Guid? SingleUserId)
	{
		public volatile bool Expired;
	}
}
