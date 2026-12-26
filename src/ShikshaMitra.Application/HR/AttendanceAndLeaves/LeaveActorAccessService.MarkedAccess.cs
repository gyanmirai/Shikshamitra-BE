using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.Permissions;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveActorAccessService
{
	internal async Task EnsureIndependentApproverAsync(Guid employeeId)
	{
		if (currentUser.Id is not Guid userId || currentTenant.Id is null)
			throw new AbpAuthorizationException();
		if (await people.IsOwnRecordAsync(employeeId, userId))
			throw new AbpAuthorizationException();
	}

	internal async Task EnsureMarkedApproverAsync(Guid employeeId, bool allowOwnRequest = false)
	{
		var userId = currentUser.Id ?? throw new AbpAuthorizationException();
		var tenantId = currentTenant.Id ?? throw new AbpAuthorizationException();
		if (!await permissionChecker.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_LeaveCenter.Add))
			throw new AbpAuthorizationException();

		var scope = await hrScope.GetUserScopeAsync(userId);
		if (scope.TenantId != tenantId || !HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope))
			throw new AbpAuthorizationException();

		var scopedEmployees = await employeeScope.BuildScopedEmployeeQueryAsync(scope);
		if (!await asyncExecuter.AnyAsync(scopedEmployees.Where(employee => employee.Id == employeeId)))
			throw new AbpAuthorizationException();

		if (!allowOwnRequest) await EnsureIndependentApproverAsync(employeeId);
		if (HrUserScopeAccess.HasHrWideAccess(scope) && await adminAccess.IsAdminAsync(userId))
			return;

		var actorEmployeeId = await employeeRepository.FindUniqueEmployeeIdForTenantUserAsync(tenantId, userId)
			?? throw new AbpAuthorizationException();
		if (allowOwnRequest && actorEmployeeId == employeeId)
			return;

		await reportingChain.EnsureActorMayChangeLeaveStatusAsync(employeeId, actorEmployeeId);
	}

	internal async Task<Guid> ResolveMarkedCreateTargetAsync(Guid? employeeId, bool selfService)
	{
		if (selfService)
			return await FindSelfEmployeeIdAsync() ?? throw new AbpAuthorizationException();

		var targetId = employeeId ?? throw new BusinessException(HRErrorCodes.LeaveTargetEmployeeRequired);
		await EnsureMarkedApproverAsync(targetId, allowOwnRequest: true);
		return targetId;
	}

	internal async Task<bool> CanApproveMarkedAsync(Guid employeeId)
	{
		try
		{
			await EnsureMarkedApproverAsync(employeeId);
			return true;
		}
		catch (AbpAuthorizationException)
		{
			return false;
		}
		catch (BusinessException exception) when (exception.Code is
			HRErrorCodes.LeaveApproverNotInReportingChain or HRErrorCodes.LeaveReportingManagerCycle)
		{
			return false;
		}
	}

	internal Task<Guid?> FindSelfEmployeeIdAsync() =>
		currentTenant.Id is Guid tenantId && currentUser.Id is Guid userId
			? employeeRepository.FindUniqueEmployeeIdForTenantUserAsync(tenantId, userId)
			: Task.FromResult<Guid?>(null);

	internal async Task<(IReadOnlyCollection<Guid>? Legacy, IReadOnlyCollection<Guid>? Marked)> ResolveStaffReadScopesAsync(Guid? targetId = null)
	{
		// A school-wide administrator reads every request, so their own staff record decides nothing here.
		if (currentUser.Id is Guid userId && currentTenant.Id.HasValue && await hrScope.IsSchoolWideAdminAsync(userId))
			return (null, await ResolveMarkedStaffReadScopeAsync(targetId));

		var team = await ResolveScopedEmployeeIdsAsync(await ResolveContextAsync());
		return (team, await ResolveMarkedStaffReadScopeAsync(targetId, team));
	}

	/// <param name="team">The caller and everyone who reports to them, when already resolved in this request.</param>
	private async Task<IReadOnlyCollection<Guid>?> ResolveMarkedStaffReadScopeAsync(
		Guid? targetId = null, IReadOnlyCollection<Guid>? team = null)
	{
		if (currentTenant.Id is not Guid tenantId || currentUser.Id is not Guid userId ||
			!await permissionChecker.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_LeaveCenter.View))
			return [];

		var scope = await hrScope.GetUserScopeAsync(userId);
		if (scope.TenantId != tenantId || !HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope))
			return [];

		if (HrUserScopeAccess.HasHrWideAccess(scope) && await adminAccess.IsAdminAsync(userId))
			return null;

		if (team is null)
		{
			if (await FindSelfEmployeeIdAsync() is not Guid actorId)
				return [];
			team = await ResolveScopedEmployeeIdsAsync(new LeaveActorContext(false, actorId));
		}
		if (targetId is Guid target && !team!.Contains(target))
			return [];

		var employees = await employeeScope.BuildScopedEmployeeQueryAsync(scope);
		if (targetId is Guid requested)
			return await asyncExecuter.ToListAsync(employees.Where(employee => employee.Id == requested).Select(employee => employee.Id));

		var allowed = team!.ToArray();
		return await asyncExecuter.ToListAsync(
			employees.Where(employee => Enumerable.Contains(allowed, employee.Id)).Select(employee => employee.Id));
	}

	internal async Task EnsureCanReadLeaveAsync(LeaveReadTarget target, bool selfService)
	{
		if (selfService)
		{
			var employeeId = target.IsMarked
				? await FindSelfEmployeeIdAsync()
				: await ResolveCurrentActorEmployeeIdStrictAsync();
			if (employeeId != target.EmployeeId)
				throw new AbpAuthorizationException();

			return;
		}

		if (!target.IsMarked)
		{
			await EnsureActorCanAccessEmployeeAsync(target.EmployeeId);
			return;
		}

		var scope = await ResolveMarkedStaffReadScopeAsync(target.EmployeeId);
		if (scope is not null && !scope.Contains(target.EmployeeId))
			throw new AbpAuthorizationException();
	}
}
