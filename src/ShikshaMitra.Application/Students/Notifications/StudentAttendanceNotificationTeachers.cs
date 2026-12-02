using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Common;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false)]
public sealed class StudentAttendanceNotificationTeachers(ICurrentTenant tenant, IUserScopeService userScopes,
	AdminPermissionAccess identities, IPermissionChecker permissions, ICurrentPrincipalAccessor principalAccessor, IRepository<ClassTeacher, Guid> assignments,
	IRepository<Employee, Guid> employees, IRepository<IdentityUser, Guid> users, IAsyncQueryableExecuter queries)
	: ITransientDependency
{
	internal async Task<IReadOnlyList<(NotificationRecipientRefDto Recipient, ClaimsPrincipal Principal)>> FindAsync(
		NotificationIntentContext context, StudentScopeAccessService.AcademicOrganizationScopeRow placement,
		DateTimeOffset now, string viewPermission, CancellationToken token, string? submitPermission = null)
	{
		if (context.TenantId != tenant.Id || context.TenantId == Guid.Empty) return [];
		var targetUser = context.DeliveryRecipient?.UserId;
		var targetEmployee = context.DeliveryRecipient?.EmployeeId;
		var query = from assignment in await assignments.GetQueryableAsync()
			join employee in await employees.GetQueryableAsync() on assignment.TeacherId equals employee.Id
			join user in await users.GetQueryableAsync() on employee.UserId equals (Guid?)user.Id
			where assignment.TenantId == context.TenantId && employee.TenantId == context.TenantId && user.TenantId == context.TenantId &&
				assignment.Status == ClassTeacherAssignmentStatus.Active && assignment.StandardId == placement.StandardId && assignment.DivisionId == context.SourceId &&
				(!assignment.AcademicYearId.HasValue || assignment.AcademicYearId == placement.AcademicYearId) &&
				employee.EmployeeStatusType == EmployeeStatusType.Active && user.IsActive &&
				(!user.LockoutEnabled || !user.LockoutEnd.HasValue || user.LockoutEnd <= now) &&
				(!targetUser.HasValue || user.Id == targetUser) && (!targetEmployee.HasValue || employee.Id == targetEmployee)
			select new { UserId = user.Id, EmployeeId = employee.Id };

		var rows = await queries.ToListAsync(query.Distinct().OrderBy(row => row.UserId).ThenBy(row => row.EmployeeId), token);
		var result = new List<(NotificationRecipientRefDto, ClaimsPrincipal)>();
		foreach (var row in rows.DistinctBy(row => row.UserId))
		{
			var roles = await identities.GetRolesAsync(row.UserId);
			if (roles == null || !StudentRecordScope.HasAccess(placement, await userScopes.GetUserScopeAsync(row.UserId, token)))
				continue;
			var claims = new[] { new Claim(AbpClaimTypes.UserId, row.UserId.ToString()), new Claim(AbpClaimTypes.TenantId, context.TenantId.ToString()) }
				.Concat(roles.Select(role => new Claim(AbpClaimTypes.Role, role)));
			var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "StudentAttendanceNotification", AbpClaimTypes.UserName, AbpClaimTypes.Role));
			using var actor = principalAccessor.Change(principal);
			if (await permissions.IsGrantedAsync(principal, viewPermission) &&
				(submitPermission == null || await permissions.IsGrantedAsync(principal, submitPermission)))
				result.Add((new("AssignedTeacher", UserId: row.UserId, EmployeeId: row.EmployeeId), principal));
		}
		return result;
	}
}
