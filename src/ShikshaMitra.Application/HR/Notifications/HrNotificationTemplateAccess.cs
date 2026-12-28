using System;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Notification;

namespace ShikshaMitra.HR.Notifications;

/// <summary>HR wording is school-wide, so it follows the HR notification settings permissions.</summary>
[ExposeServices(typeof(INotificationTemplateAccessPolicy))]
public sealed class HrNotificationTemplateAccess(HrNotificationAccess access, IPermissionChecker permissions)
	: INotificationTemplateAccessPolicy, ITransientDependency
{
	public bool SupportsEvent(string eventKey) => HrNotificationEventKeys.Contains(eventKey);

	public async Task EnsureAsync(string eventKey, Guid? academicMediumId, NotificationTemplateAction action, CancellationToken cancellationToken)
	{
		var permission = action switch
		{
			NotificationTemplateAction.Read => Permission.View,
			NotificationTemplateAction.Write => Permission.Add,
			NotificationTemplateAction.Delete => Permission.Delete,
			_ => throw new AbpAuthorizationException()
		};
		if (!SupportsEvent(eventKey) || academicMediumId.HasValue || !await permissions.IsGrantedAsync(permission))
			throw new AbpAuthorizationException();
		await access.RequireSchoolAsync();
	}
}
