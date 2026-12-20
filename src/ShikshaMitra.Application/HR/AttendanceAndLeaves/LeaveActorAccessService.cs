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

public class LeaveActorAccessService(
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
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	private static readonly IReadOnlyDictionary<string, string[]> SeededLoginEmployeeEmailAliases =
		new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
		{
			["admin-ddvs"] = ["admin-ddvs@ddvs.com", "admin1@gmail.com", "ddvs@gmail.com"],
			["admin-ops"] = ["admin-ops@ddvs.com", "admin2@ddvs.com"],
			["principal-demo-gseb"] = ["principal-demo-gseb@ddvs.com", "principal@school.com"],
			["principal-gseb"] = ["principal-gseb@ddvs.com", "principal1@ddvs.com", "rajesh.kumar@school.edu", "hiren.vadher@ddvs.com"],
			["principal-cbse"] = ["principal-cbse@ddvs.com", "principle1@ddvs.com"],
			["teacher-demo-1"] = ["teacher-demo-1@ddvs.com", "teacher1@school.com"],
			["teacher-demo-2"] = ["teacher-demo-2@ddvs.com", "teacher2@school.com"],
			["teacher-gseb"] = ["teacher-gseb@ddvs.com", "teacher1@ddvs.com", "vikram.singh@school.edu", "sweta.badgujar@ddvs.com"],
			["hr-manager"] = ["hr-manager@ddvs.com", "hr@school.com"],
			["clerk-office"] = ["clerk-office@ddvs.com", "clerk1@ddvs.com", "clerk@school.edu", "raj.baku@ddvs.com"],
			["finance-officer"] = ["finance-officer@ddvs.com", "finance1@ddvs.com", "suresh.patil@school.edu", "punam.badgujar@ddvs.com"]
		};

	public async Task<LeaveActorContext> ResolveContextAsync()
	{
		var currentUserId = currentUser.Id
			?? throw new BusinessException(HRErrorCodes.LeaveUserNotAuthenticated);

		var actorEmployee = await ResolveCurrentUserEmployeeAsync(currentUserId);
		var isAdminBypass = IsAdminBypassUser();

		if (actorEmployee is null && !isAdminBypass)
		{
			throw new BusinessException(HRErrorCodes.LeaveEmployeeNotFound);
		}

		return new LeaveActorContext(isAdminBypass, actorEmployee?.Id);
	}

	public async Task<Guid> ResolveCurrentActorEmployeeIdStrictAsync()
	{
		var actorContext = await ResolveContextAsync();
		return actorContext.ActorEmployeeId
			?? throw new BusinessException(HRErrorCodes.LeaveEmployeeNotFound);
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
			return await FindMarkedSelfEmployeeIdAsync() ?? throw new AbpAuthorizationException();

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

	internal Task<Guid?> FindMarkedSelfEmployeeIdAsync() =>
		currentTenant.Id is Guid tenantId && currentUser.Id is Guid userId
			? employeeRepository.FindUniqueEmployeeIdForTenantUserAsync(tenantId, userId)
			: Task.FromResult<Guid?>(null);

	internal async Task<(IReadOnlyCollection<Guid>? Legacy, IReadOnlyCollection<Guid>? Marked)> ResolveStaffReadScopesAsync(Guid? targetId = null)
	{
		var marked = await ResolveMarkedStaffReadScopeAsync(targetId);
		try
		{
			var actor = await ResolveContextAsync();
			return (await ResolveScopedEmployeeIdsAsync(actor), marked);
		}
		catch (BusinessException error) when (error.Code == HRErrorCodes.LeaveEmployeeNotFound && marked is null)
		{
			return ([], marked);
		}
	}

	private async Task<IReadOnlyCollection<Guid>?> ResolveMarkedStaffReadScopeAsync(Guid? targetId = null)
	{
		if (currentTenant.Id is not Guid tenantId || currentUser.Id is not Guid userId ||
			!await permissionChecker.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_LeaveCenter.View))
			return [];

		var scope = await hrScope.GetUserScopeAsync(userId);
		if (scope.TenantId != tenantId || !HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope))
			return [];

		if (HrUserScopeAccess.HasHrWideAccess(scope) && await adminAccess.IsAdminAsync(userId))
			return null;

		var actor = await FindMarkedSelfEmployeeIdAsync();
		if (actor is not Guid actorId)
			return [];

		var hierarchy = await reportingHierarchy.GetDescendantIdsAsync(actorId);
		hierarchy.Add(actorId);
		if (targetId is Guid target && !hierarchy.Contains(target))
			return [];

		var employees = await employeeScope.BuildScopedEmployeeQueryAsync(scope);
		if (targetId is Guid requested)
			return await asyncExecuter.ToListAsync(employees.Where(employee => employee.Id == requested).Select(employee => employee.Id));

		var allowed = hierarchy.ToArray();
		return await asyncExecuter.ToListAsync(
			employees.Where(employee => Enumerable.Contains(allowed, employee.Id)).Select(employee => employee.Id));
	}

	internal async Task EnsureCanReadLeaveAsync(LeaveReadTarget target, bool selfService)
	{
		if (selfService)
		{
			var employeeId = target.IsMarked
				? await FindMarkedSelfEmployeeIdAsync()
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

	private async Task<Employee?> ResolveCurrentUserEmployeeAsync(Guid currentUserId)
	{
		var actorEmployee = await employeeRepository.GetEmployeeByUserIdAsync(currentUserId);
		if (actorEmployee is not null)
		{
			return actorEmployee;
		}

		var (candidateEmails, canRelinkSeededAlias) = ResolveCurrentUserEmployeeCandidateEmails();
		if (candidateEmails.Count == 0)
		{
			return null;
		}

		var employees = await employeeRepository.GetListAsync();
		var employee = employees.FirstOrDefault(x =>
			!string.IsNullOrWhiteSpace(x.Email) &&
			candidateEmails.Contains(x.Email, StringComparer.OrdinalIgnoreCase));
		if (employee is null)
		{
			return null;
		}

		if (employee.UserId.HasValue && employee.UserId.Value != currentUserId && !canRelinkSeededAlias)
		{
			return null;
		}

		return employee;
	}

	private (List<string> Emails, bool CanRelinkSeededAlias) ResolveCurrentUserEmployeeCandidateEmails()
	{
		var emails = new List<string>();
		if (!string.IsNullOrWhiteSpace(currentUser.Email))
		{
			emails.Add(currentUser.Email);
		}

		var canRelinkSeededAlias = false;
		var userName = currentUser.UserName;
		if (!string.IsNullOrWhiteSpace(userName) &&
		    SeededLoginEmployeeEmailAliases.TryGetValue(userName, out var aliases))
		{
			emails.AddRange(aliases);
			canRelinkSeededAlias = true;
		}

		return (emails
			.Where(x => !string.IsNullOrWhiteSpace(x))
			.Select(x => x.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList(), canRelinkSeededAlias);
	}

	private bool IsAdminBypassUser()
	{
		return currentUser.IsInRole("admin")
			|| currentUser.IsInRole("Administrator");
	}
}

public readonly record struct LeaveActorContext(bool IsAdminBypass, Guid? ActorEmployeeId);
