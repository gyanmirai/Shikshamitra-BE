using System;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Notification;

namespace ShikshaMitra.Finance.Notifications;

[ExposeServices(typeof(INotificationTemplateAccessPolicy), typeof(FinanceNotificationStaffAccess))]
public sealed class FinanceNotificationStaffAccess(ICurrentTenant tenant, ICurrentUser current,
	IRepository<IdentityUser, Guid> users, IUserScopeAccessService scopes, IPermissionChecker permissions,
	StudentScopeAccessService studentScopes) : INotificationTemplateAccessPolicy, ITransientDependency
{
	internal Task<(Guid TenantId, Guid ActorId, UserScopeContext Scope)> RequireAsync(string permission, CancellationToken cancellationToken) =>
		AcademicNotificationIdentityAccess.RequireAsync(tenant, current, users, scopes, permissions, permission, cancellationToken);

	public bool SupportsEvent(string eventKey) => FinanceNotificationEventKeys.Contains(eventKey);

	public async Task EnsureAsync(string eventKey, Guid? academicMediumId, NotificationTemplateAction action, CancellationToken cancellationToken)
	{
		if (!SupportsEvent(eventKey)) throw new AbpAuthorizationException();
		var permission = action switch
		{
			NotificationTemplateAction.Read => Permissions.View,
			NotificationTemplateAction.Write => Permissions.Add,
			NotificationTemplateAction.Delete => Permissions.Delete,
			_ => throw new AbpAuthorizationException()
		};
		var (_, _, scope) = await RequireAsync(permission, cancellationToken);
		if (academicMediumId is Guid mediumId)
		{
			if (action == NotificationTemplateAction.Read) await studentScopes.EnsureCanAccessMediumAsync(mediumId, nameof(EnsureAsync));
			else await studentScopes.EnsureCanManageMediumAsync(mediumId, nameof(EnsureAsync));
		}
		else if (action != NotificationTemplateAction.Read && !scope.HasTenantWideScope()) throw new AbpAuthorizationException();
	}
}
