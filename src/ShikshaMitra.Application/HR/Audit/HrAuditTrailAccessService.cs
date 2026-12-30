using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Audit;

[RemoteService(false)]
public class HrAuditTrailAccessService(
	IPermissionChecker permissions,
	IUserScopeService scopes,
	IRepository<HrPolicyAssignment, Guid> assignments,
	HrReportPolicyScopeService policyScope,
	HrEmployeeScopeQueryService employees)
	: ApplicationService, ITransientDependency
{
	private static readonly string[] PolicyTypes =
	[
		"work_calendar_policy", "payroll_policy", "attendance_policy",
		"leave_policy", "policy_assignment", "policy_version"
	];

	internal async Task<string[]> AllowedTypesAsync(bool schoolWide, ClaimsPrincipal? principal = null)
	{
		Task<bool> Granted(string permission) => principal == null
			? permissions.IsGrantedAsync(permission)
			: permissions.IsGrantedAsync(principal, permission);

		var allowed = new List<string>();
		if (await Granted(ShikshaMitraSubmodulePermissions.HR.Policies.ViewAudit))
			allowed.AddRange(PolicyTypes);
		if (await Granted(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_Evaluations.ViewAudit))
			allowed.Add("employee_attendance");
		if (schoolWide && await Granted(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.ViewAudit))
		{
			allowed.Add("payroll_run");
			allowed.Add("salary_payment_exception");
			if (await Granted(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.View))
				allowed.Add("employee_bank");
		}
		return [.. allowed];
	}

	internal async Task<IQueryable<HrAuditEvent>> ApplyAsync(IQueryable<HrAuditEvent> query, string? entityType)
	{
		if (CurrentTenant.Id is not { } tenantId || CurrentUser.Id is not { } userId)
			throw new AbpAuthorizationException();
		var scope = await scopes.GetUserScopeAsync(userId);
		if (scope.TenantId != tenantId || !HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope))
			throw new AbpAuthorizationException();

		var wide = HrUserScopeAccess.HasHrWideAccess(scope);
		var allowed = await AllowedTypesAsync(wide);
		if (!string.IsNullOrWhiteSpace(entityType))
		{
			var requested = HrAuditTrailQuery.Normalize(entityType);
			if (!allowed.Contains(requested)) throw new AbpAuthorizationException();
			allowed = [requested];
		}

		query = query.Where(x => x.TenantId == tenantId && Enumerable.Contains(allowed, x.EntityType));
		if (wide) return query;

		if (allowed.Contains("policy_assignment"))
		{
			var visible = await policyScope.ApplyScopeAsync(await assignments.GetQueryableAsync(), scope);
			query = query.Where(x => x.EntityType != "policy_assignment" || visible.Any(a => a.Id == x.EntityId));
		}
		if (allowed.Contains("employee_attendance"))
		{
			var staff = await employees.BuildScopedEmployeeQueryAsync(scope);
			var rows = await employees.BuildScopedAttendanceQueryAsync(scope);
			query = query.Where(x => x.EntityType != "employee_attendance" ||
				rows.Any(row => row.Id == x.EntityId && staff.Any(employee => employee.Id == row.EmployeeId)));
		}
		return query;
	}
}
