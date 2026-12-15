using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.Security.Claims;
using Volo.Abp.Timing;
using static ShikshaMitra.Communication.Notifications.StudentNotificationEventKeys;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false)]
public sealed class StudentLifecycleNotificationAudience(IRepository<IdentityUser, Guid> users, IRepository<IdentityRole, Guid> roles,
	IRepository<StudentOnboardingCase, Guid> cases, IAsyncQueryableExecuter queries, AdminPermissionAccess identities,
	IPermissionChecker permissions, ICurrentPrincipalAccessor principals, IUserScopeService scopes,
	AdmissionApplicationScopeAccessService admissions, IClock clock) : ITransientDependency
{
	internal static string PermissionFor(string sourceType) => sourceType == ParentRegistrationSource
		? ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View
		: ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View;

	internal async Task<IReadOnlyList<NotificationRecipientRefDto>> FindAsync(NotificationIntentContext context, Guid targetId,
		CancellationToken token)
	{
		var tenantId = context.TenantId;
		var deliveryUser = context.DeliveryRecipient?.UserId;
		var captured = context.AffectedRecipients.Select(recipient => recipient.UserId.GetValueOrDefault()).ToArray();
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		var staffRoles = (await roles.GetQueryableAsync()).Where(role => role.TenantId == tenantId &&
			role.NormalizedName != "STUDENT" && role.NormalizedName != "PARENT");
		var eligible = (await users.GetQueryableAsync()).Where(user => user.TenantId == tenantId && user.IsActive && !user.IsDeleted &&
			user.Roles.Any(membership => staffRoles.Any(role => role.Id == membership.RoleId)));
		if (deliveryUser is Guid userId) eligible = eligible.Where(user => user.Id == userId);
		else if (captured.Length > 0) eligible = eligible.Where(user => Enumerable.Contains(captured, user.Id));
		var candidates = await queries.ToListAsync(eligible.OrderBy(user => user.Id)
			.Select(user => new { user.Id, user.LockoutEnabled, user.LockoutEnd }), token);
		var audience = new List<NotificationRecipientRefDto>();
		foreach (var candidate in candidates)
		{
			if (candidate.LockoutEnabled && candidate.LockoutEnd > now) continue;
			var id = candidate.Id;
			var names = await identities.GetRolesAsync(id);
			if (names == null || !names.Any(name => EmployeeRoleAudience.ForRoleName(name) == EmployeeRoleAudience.Employee)) continue;
			var claims = new[] { new Claim(AbpClaimTypes.UserId, id.ToString()), new Claim(AbpClaimTypes.TenantId, tenantId.ToString()) }
				.Concat(names.Select(name => new Claim(AbpClaimTypes.Role, name)));
			var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "StudentLifecycleNotification", AbpClaimTypes.UserName, AbpClaimTypes.Role));
			using var actor = principals.Change(principal);
			if (!await permissions.IsGrantedAsync(principal, PermissionFor(context.SourceType))) continue;
			var scopedIds = context.SourceType == ParentRegistrationSource
				? (await admissions.GetScopedApplicationsAsync()).Select(application => application.Id)
				: (await ReadableCasesAsync(tenantId, await scopes.GetUserScopeAsync(id, token))).Select(item => item.Id);
			if (await queries.AnyAsync(scopedIds.Where(candidate => candidate == targetId), token))
				audience.Add(new(context.SourceType == ParentRegistrationSource ? "AdmissionsStaff" : "OnboardingStaff", UserId: id));
		}
		return audience;
	}

	internal async Task<IQueryable<StudentOnboardingCase>> ReadableCasesAsync(Guid tenantId, UserScopeContext scope) =>
		StudentOnboardingAppService.ApplyCaseScope((await cases.GetQueryableAsync()).Where(item => item.TenantId == tenantId && !item.IsDeleted), scope);
}
