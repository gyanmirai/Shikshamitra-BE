using System;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.Notifications;

[ExposeServices(typeof(INotificationTemplateAccessPolicy))]
public sealed class StudentNotificationTemplateAccessPolicy(StudentNotificationStaffAccess access, StudentScopeAccessService studentScopes)
	: INotificationTemplateAccessPolicy, ITransientDependency
{
	public bool SupportsEvent(string eventKey) => NotificationTemplateEventModule.Contains(eventKey, CommunicationSourceModule.Student);

	public async Task EnsureAsync(string eventKey, Guid? academicMediumId, NotificationTemplateAction action, CancellationToken cancellationToken)
	{
		if (!SupportsEvent(eventKey)) throw new AbpAuthorizationException();
		var permission = action switch
		{
			NotificationTemplateAction.Read => StudentNotificationStaffAccess.View,
			NotificationTemplateAction.Write => StudentNotificationStaffAccess.Add,
			NotificationTemplateAction.Delete => StudentNotificationStaffAccess.Delete,
			_ => throw new AbpAuthorizationException()
		};
		var (_, _, scope) = await access.RequireAsync(permission, cancellationToken);
		if (academicMediumId is Guid mediumId)
		{
			if (action == NotificationTemplateAction.Read) await studentScopes.EnsureCanAccessMediumAsync(mediumId, nameof(EnsureAsync));
			else await studentScopes.EnsureCanManageMediumAsync(mediumId, nameof(EnsureAsync));
		}
		else if (action != NotificationTemplateAction.Read && !scope.HasTenantWideScope()) throw new AbpAuthorizationException();
	}
}
