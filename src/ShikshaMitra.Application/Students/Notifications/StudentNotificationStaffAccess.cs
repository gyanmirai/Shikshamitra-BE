using System;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.Students.Notifications;

public sealed class StudentNotificationStaffAccess(ICurrentTenant tenant, ICurrentUser current,
	IRepository<IdentityUser, Guid> users, IUserScopeAccessService scopes, IPermissionChecker permissions) : ITransientDependency
{
	internal const string View = ShikshaMitraSubmodulePermissions.Students.Notification_AttendanceManagement.View;
	internal const string Add = ShikshaMitraSubmodulePermissions.Students.Notification_AttendanceManagement.Add;
	internal const string Delete = ShikshaMitraSubmodulePermissions.Students.Notification_AttendanceManagement.Delete;

	internal Task<(Guid TenantId, Guid ActorId, UserScopeContext Scope)> RequireAsync(string permission,
		CancellationToken cancellationToken) =>
		AcademicNotificationIdentityAccess.RequireAsync(tenant, current, users, scopes, permissions, permission, cancellationToken);
}
