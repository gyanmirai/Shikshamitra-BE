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

public partial class LeaveActorAccessService(
	IEmployeeRepository employeeRepository,
	EmployeeReportingHierarchyReader reportingHierarchy,
	LeaveValidationService leaveValidationService,
	ICurrentUser currentUser,
	ICurrentTenant currentTenant,
	IPermissionChecker permissionChecker,
	HrUserScopeAccessService hrScope,
	HrEmployeeScopeQueryService employeeScope,
	AdminPermissionAccess adminAccess,
	LeaveReportingChainService reportingChain,
	EmploymentPersonReader people,
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	public async Task<LeaveActorContext> ResolveContextAsync()
	{
		var currentUserId = currentUser.Id
			?? throw new BusinessException(HRErrorCodes.LeaveUserNotAuthenticated);

		var tenantId = currentTenant.Id ?? throw new AbpAuthorizationException();
		var actorEmployeeId = await employeeRepository.FindUniqueEmployeeIdForTenantUserAsync(tenantId, currentUserId);
		var isAdminBypass = await hrScope.IsSchoolWideAdminAsync(currentUserId);

		if (actorEmployeeId is null && !isAdminBypass)
		{
			throw new BusinessException(HRErrorCodes.LeaveEmployeeNotFound);
		}

		return new LeaveActorContext(isAdminBypass, actorEmployeeId);
	}

	public async Task<Guid> ResolveCurrentActorEmployeeIdStrictAsync()
	{
		if (currentUser.Id is null) throw new BusinessException(HRErrorCodes.LeaveUserNotAuthenticated);
		return await FindSelfEmployeeIdAsync()
			?? throw new BusinessException(HRErrorCodes.LeaveEmployeeNotFound);
	}

	public async Task EnsureMayCreateLeaveOnBehalfAsync(Guid targetEmployeeId, LeaveActorContext actorContext)
	{
		if (actorContext.IsAdminBypass || targetEmployeeId == actorContext.ActorEmployeeId)
		{
			return;
		}

		await leaveValidationService.EnsureActorMayChangeLeaveStatusAsync(
			targetEmployeeId,
			actorContext.ActorEmployeeId!.Value);
	}

	public async Task EnsureActorCanAccessEmployeeAsync(Guid targetEmployeeId)
	{
		var actorContext = await ResolveContextAsync();
		if (actorContext.IsAdminBypass)
		{
			return;
		}

		if (!actorContext.ActorEmployeeId.HasValue)
		{
			throw new AbpAuthorizationException("Access denied: You do not have leave access.");
		}

		var scopedEmployeeIds = await ResolveScopedEmployeeIdsAsync(actorContext);
		if (scopedEmployeeIds is { Count: > 0 } && scopedEmployeeIds.Contains(targetEmployeeId))
		{
			return;
		}

		throw new AbpAuthorizationException("Access denied: You can only access your own or reporting staff' leave requests.");
	}

	public async Task<IReadOnlyCollection<Guid>?> ResolveScopedEmployeeIdsAsync(LeaveActorContext actorContext)
	{
		if (actorContext.IsAdminBypass)
		{
			return null;
		}

		if (!actorContext.ActorEmployeeId.HasValue)
		{
			return [];
		}

		var actorEmployeeId = actorContext.ActorEmployeeId.Value;
		var scoped = await reportingHierarchy.GetDescendantIdsAsync(actorEmployeeId);
		scoped.Insert(0, actorEmployeeId);
		return scoped;
	}

	public static void EnsureLeaveBelongsToActor(Guid leaveEmployeeId, Guid actorEmployeeId)
	{
		if (leaveEmployeeId != actorEmployeeId)
		{
			throw new AbpAuthorizationException("Access denied: You can only access your own leave requests.");
		}
	}
}

public readonly record struct LeaveActorContext(bool IsAdminBypass, Guid? ActorEmployeeId);
