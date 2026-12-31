using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Employees;

[RemoteService(false)]
public class EmployeeAuthorizationService(
	IEmployeeRepository employeeRepository,
	IPermissionChecker permissionChecker,
	ICurrentUser currentUser,
	ICurrentTenant currentTenant,
	IUserScopeService userScopeService,
	HrUserScopeAccessService hrScopeAccessService,
	HrEmployeeScopeQueryService employeeScopeQueryService)
	: ApplicationService, IEmployeeAuthorizationService
{
	public async Task CheckEmployeeAccessAsync(Guid employeeId, bool requireOwnership = false)
	{
		var userId = RequireCurrentUserId();
		// Access decisions use employee fields and live stage checks, never documents.
		var employee = await employeeRepository.GetAsync(employeeId, includeDetails: false);
		EnsureSameTenant(employee, "Access denied: Cross-tenant access not allowed.");

		var canReadEmployeeList = await CanReadEmployeeListAsync();
		var isOwnData = employee.UserId == userId;
		if (requireOwnership)
		{
			if (!isOwnData && !canReadEmployeeList)
			{
				throw new AbpAuthorizationException("Access denied: You can only access your own data.");
			}

			if (!isOwnData)
			{
				await EnsureEmployeeInCurrentUserScopeAsync(employee, nameof(CheckEmployeeAccessAsync), allowCreationDraft: true);
			}

			return;
		}

		if (!canReadEmployeeList && !isOwnData)
		{
			throw new AbpAuthorizationException("Access denied: Insufficient permissions to access staff data.");
		}

		if (!isOwnData)
		{
			await EnsureEmployeeInCurrentUserScopeAsync(employee, nameof(CheckEmployeeAccessAsync), allowCreationDraft: true);
		}
	}

	public async Task CheckEmployeeModifyAccessAsync(Guid employeeId)
	{
		var employee = await employeeRepository.GetAsync(employeeId, includeDetails: false);
		EnsureSameTenant(employee, "Access denied: Cross-tenant modification not allowed.");

		if (!await CanModifyEmployeeListAsync())
		{
			throw new AbpAuthorizationException("Access denied: Staff edit permission is required to modify staff data.");
		}

		await EnsureEmployeeInCurrentUserScopeAsync(employee, nameof(CheckEmployeeModifyAccessAsync), allowCreationDraft: true);
	}

	public async Task CheckEmployeeScopedPermissionAsync(Guid employeeId, string permission)
	{
		if (!currentUser.Id.HasValue || !await permissionChecker.IsGrantedAsync(permission))
			throw new AbpAuthorizationException("Access denied: The required module permission is missing.");
		var employee = await employeeRepository.GetAsync(employeeId, includeDetails: false);
		EnsureSameTenant(employee, "Access denied: Cross-tenant access not allowed.");
		await EnsureEmployeeInCurrentUserScopeAsync(employee, nameof(CheckEmployeeScopedPermissionAsync));
	}

	public async Task CheckEmployeeScopeAccessAsync(Guid employeeId)
	{
		var userId = RequireCurrentUserId();
		var employee = await employeeRepository.GetAsync(employeeId, includeDetails: false);
		EnsureSameTenant(employee, "Access denied: Cross-tenant access not allowed.");

		if (employee.UserId == userId)
		{
			return;
		}

		await EnsureEmployeeInCurrentUserScopeAsync(employee, nameof(CheckEmployeeScopeAccessAsync));
	}

	private Guid RequireCurrentUserId() =>
		currentUser.Id is Guid id && id != Guid.Empty
			? id
			: throw new AbpAuthorizationException("Access denied: Authenticated user is required.");

	private void EnsureSameTenant(Employee employee, string message)
	{
		var currentTenantId = NormalizeTenantId(currentTenant.Id);
		if (currentTenantId.HasValue && NormalizeTenantId(employee.TenantId) != currentTenantId)
		{
			throw new AbpAuthorizationException(message);
		}
	}

	private static Guid? NormalizeTenantId(Guid? tenantId) =>
		tenantId == Guid.Empty ? null : tenantId;

	private async Task<bool> CanReadEmployeeListAsync() =>
		await permissionChecker.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View) ||
		await CanModifyEmployeeListAsync();

	private async Task<bool> CanModifyEmployeeListAsync() =>
		await permissionChecker.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit);

	private async Task EnsureEmployeeInCurrentUserScopeAsync(Employee employee, string operation, bool allowCreationDraft = false)
	{
		var employeeId = employee.Id;
		var userId = RequireCurrentUserId();
		var scope = await userScopeService.GetUserScopeAsync(userId);
		if (HrUserScopeAccess.HasHrWideAccess(scope))
		{
			return;
		}

		if (!HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope))
		{
			hrScopeAccessService.LogDeniedAccess(scope, operation, "Employee", employeeId);
			throw new AbpAuthorizationException("Access denied: Staff is outside your organization scope.");
		}

		var stageLookup = await employeeScopeQueryService.BuildEmployeeStageLookupAsync([employeeId]);
		if (!stageLookup.TryGetValue(employeeId, out var stageIds) || stageIds.Count == 0)
		{
			if (allowCreationDraft &&
				employee.CreatorId == userId &&
				employee.EmployeeStatusType == EmployeeStatusType.Inactive &&
				!employee.StatusLastChangedAt.HasValue &&
				await permissionChecker.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Add) &&
				(await employeeScopeQueryService.GetAccessibleStageIdsAsync(scope)).Count > 0 &&
				!await employeeScopeQueryService.HasOrganizationAssignmentHistoryAsync(employeeId))
			{
				return;
			}

			hrScopeAccessService.LogDeniedAccess(scope, operation, "Employee", employeeId);
			throw new AbpAuthorizationException("Access denied: Staff is outside your organization scope.");
		}

		var accessibleIds = await hrScopeAccessService.FilterEmployeeIdsByStagesAsync(
			[employeeId],
			stageLookup.ToDictionary(x => x.Key, x => (IReadOnlyCollection<Guid>)x.Value),
			scope,
			includeUnknownStageEmployees: false);

		if (accessibleIds.Count == 0)
		{
			hrScopeAccessService.LogDeniedAccess(scope, operation, "Employee", employeeId);
			throw new AbpAuthorizationException("Access denied: Staff is outside your organization scope.");
		}
	}
}
