using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Security.Permissions;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement;
using HrPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.HR.Notifications;

/// <summary>
/// Finds who an HR notification is for. A save collects candidates with a fixed number of queries.
/// Planning and delivery recheck every person's sign-in, employment, permission and staff scope.
/// </summary>
public sealed class HrNotificationAudience(ICurrentTenant tenant, IRepository<IdentityUser, Guid> users,
	IRepository<IdentityRole, Guid> roles, IRepository<PermissionGrant, Guid> grants, IEmployeeRepository employees,
	PayrollApprovalAccess access, HrUserScopeAccessService scopes, HrEmployeeScopeQueryService employeeScope,
	EmploymentPersonReader people, IAsyncQueryableExecuter queries) : ITransientDependency
{
	private const int MaxReportingDepth = 64;

	internal static bool IsCapture(NotificationIntentContext context) => context.IntentId == Guid.Empty;

	/// <summary>Recipients of this event, without the person who caused it.</summary>
	internal async Task<List<Guid>> ResolveAsync(NotificationIntentContext context, Func<Task<IReadOnlyCollection<Guid>>> findCandidates,
		Func<Guid, Task<bool>> isAllowed, CancellationToken token)
	{
		if (tenant.Id != context.TenantId) return [];
		var chosen = context.DeliveryRecipient?.UserId is Guid single ? [single]
			: context.AffectedRecipients.Select(x => x.UserId).OfType<Guid>().ToArray();
		var capturing = IsCapture(context);
		// The save already resolved an explicit list inside this transaction.
		if (capturing && chosen.Length > 0) return chosen.Distinct().ToList();
		IReadOnlyCollection<Guid> candidates = capturing ? await findCandidates() : chosen;
		var ids = candidates.Where(id => id != Guid.Empty && id != context.ActorUserId).Distinct().ToArray();
		if (ids.Length == 0) return [];
		var current = await queries.ToListAsync((await CurrentUsersAsync()).Where(user => Enumerable.Contains(ids, user.Id))
			.Select(user => user.Id), token);
		if (capturing) return current;
		var allowed = new List<Guid>(current.Count);
		foreach (var id in current)
		{
			token.ThrowIfCancellationRequested();
			if (await isAllowed(id)) allowed.Add(id);
		}
		return allowed;
	}

	/// <summary>Active sign-ins, leaving out anyone whose employment has ended or is suspended.</summary>
	internal async Task<IQueryable<IdentityUser>> CurrentUsersAsync()
	{
		var tenantId = tenant.Id ?? throw new AbpAuthorizationException();
		var staff = (await employees.GetQueryableAsync()).Where(x => x.TenantId == tenantId);
		return (await users.GetQueryableAsync()).Where(user => user.TenantId == tenantId && user.IsActive && !user.IsDeleted &&
			(!staff.Any(x => x.UserId == user.Id) || staff.Any(x => x.UserId == user.Id &&
				(x.EmployeeStatusType == null || x.EmployeeStatusType == EmployeeStatusType.Active))));
	}

	/// <summary>Sign-ins of the given staff who are still employed.</summary>
	internal async Task<List<Guid>> FindStaffUsersAsync(IReadOnlyCollection<Guid> employeeIds, CancellationToken token)
	{
		var ids = employeeIds.ToArray();
		var staff = (await employees.GetQueryableAsync()).Where(x => Enumerable.Contains(ids, x.Id));
		return await queries.ToListAsync((await CurrentUsersAsync()).Where(user => staff.Any(x => x.UserId == user.Id))
			.Select(user => user.Id), token);
	}

	/// <summary>School administrators and everyone granted the permission directly or through a role.</summary>
	internal async Task<List<Guid>> FindHoldersAsync(string permission, CancellationToken token)
	{
		var tenantId = tenant.Id ?? throw new AbpAuthorizationException();
		var granted = await queries.ToListAsync((await grants.GetQueryableAsync())
			.Where(x => x.TenantId == tenantId && x.Name == permission && (x.ProviderName == "U" || x.ProviderName == "R"))
			.Select(x => new { x.ProviderName, x.ProviderKey }), token);
		var direct = granted.Where(x => x.ProviderName == "U").Select(x => Guid.TryParse(x.ProviderKey, out var id) ? id : Guid.Empty)
			.Where(id => id != Guid.Empty).ToArray();
		var roleNames = granted.Where(x => x.ProviderName == "R").Select(x => x.ProviderKey).ToArray();
		return await FindMembersAsync(tenantId, direct, roleNames, token);
	}

	internal async Task<List<Guid>> FindAdministratorsAsync(CancellationToken token) =>
		await FindMembersAsync(tenant.Id ?? throw new AbpAuthorizationException(), [], [], token);

	/// <summary>Managers above the employee, nearest first. A broken hierarchy has no approving manager.</summary>
	internal async Task<List<(Guid EmployeeId, Guid? UserId)>> FindReportingChainAsync(Guid employeeId, CancellationToken token)
	{
		var chain = new List<(Guid, Guid?)>();
		var visited = new HashSet<Guid> { employeeId };
		var staff = await employees.GetQueryableAsync();
		var next = await queries.FirstOrDefaultAsync(staff.Where(x => x.Id == employeeId).Select(x => x.ReportingManagerId), token);
		while (next is Guid managerId)
		{
			if (!visited.Add(managerId) || chain.Count >= MaxReportingDepth) return [];
			var manager = await queries.FirstOrDefaultAsync(staff.Where(x => x.Id == managerId)
				.Select(x => new { x.Id, x.UserId, x.ReportingManagerId }), token);
			if (manager == null) break;
			chain.Add((manager.Id, manager.UserId));
			next = manager.ReportingManagerId;
		}
		return chain;
	}

	/// <summary>The same independence, hierarchy and scope rules the leave decision itself applies.</summary>
	internal async Task<bool> CanDecideLeaveAsync(Guid userId, Guid employeeId, bool marked,
		IReadOnlyCollection<Guid> reportingChain, CancellationToken token)
	{
		if (await people.IsOwnRecordAsync(employeeId, userId)) return false;
		string[] required = marked ? [HrPermissions.LeaveManagement_LeaveCenter.View, HrPermissions.LeaveManagement_LeaveCenter.Add]
			: [HrPermissions.LeaveManagement_LeaveCenter.View];
		if (!await access.CanAsync(userId, required)) return false;
		if (!await scopes.IsSchoolWideAdminAsync(userId) &&
			(await employees.FindUniqueEmployeeIdForTenantUserAsync(tenant.Id!.Value, userId, token) is not Guid actor ||
				!reportingChain.Contains(actor))) return false;
		if (!marked) return true;
		var scope = await scopes.GetUserScopeAsync(userId);
		return scope.TenantId == tenant.Id && HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope) &&
			await queries.AnyAsync((await employeeScope.BuildScopedEmployeeQueryAsync(scope)).Where(x => x.Id == employeeId), token);
	}

	internal async Task<bool> CanDecideExitCorrectionAsync(Guid userId, Guid employeeId, Guid requestedBy) =>
		await access.CanAsync(userId, HrPermissions.Employee_EmployeeList.View, HrPermissions.PayrollManagement_RunPayroll.Lock) &&
		!await people.IsOwnRecordAsync(employeeId, userId) && !await people.IsSamePersonAsync(requestedBy, userId) &&
		await CoversStaffRecordAsync(userId, employeeId);

	internal async Task<bool> CanReadStaffRecordAsync(Guid userId, Guid employeeId) =>
		await access.CanAsync(userId, HrPermissions.Employee_EmployeeList.View) && await CoversStaffRecordAsync(userId, employeeId);

	internal async Task<bool> CanReadApplicationsAsync(Guid userId)
	{
		if (!await access.CanAsync(userId, HrPermissions.Employee_EmployeeOnboarding.View)) return false;
		var scope = await scopes.GetUserScopeAsync(userId);
		return scope.TenantId == tenant.Id && HrUserScopeAccess.HasHrWideAccess(scope);
	}

	// Uses recorded assignments because an exited person is no longer in the current staff scope.
	private async Task<bool> CoversStaffRecordAsync(Guid userId, Guid employeeId)
	{
		var scope = await scopes.GetUserScopeAsync(userId);
		if (scope.TenantId != tenant.Id) return false;
		if (HrUserScopeAccess.HasHrWideAccess(scope)) return true;
		if (!HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope)) return false;
		var stages = await employeeScope.BuildEmployeeStageLookupAsync([employeeId]);
		return (await scopes.FilterEmployeeIdsByStagesAsync([employeeId],
			stages.ToDictionary(x => x.Key, x => (IReadOnlyCollection<Guid>)x.Value), scope, includeUnknownStageEmployees: false)).Count > 0;
	}

	private async Task<List<Guid>> FindMembersAsync(Guid tenantId, Guid[] direct, string[] roleNames, CancellationToken token)
	{
		var admin = AdminPermissionAccess.RoleName.ToUpperInvariant();
		var matching = (await roles.GetQueryableAsync()).Where(role => role.TenantId == tenantId &&
			(role.NormalizedName == admin || Enumerable.Contains(roleNames, role.Name)));
		return await queries.ToListAsync((await users.GetQueryableAsync()).Where(user => user.TenantId == tenantId &&
			(Enumerable.Contains(direct, user.Id) || user.Roles.Any(link => matching.Any(role => role.Id == link.RoleId))))
			.Select(user => user.Id), token);
	}
}
