using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false), ExposeServices(typeof(INotificationRuntimeRecipientResolver))]
public sealed class TransportStaffNotificationResolver(ICurrentTenant tenant, IAcademicNotificationRecipientProjection projection)
	: INotificationRuntimeRecipientResolver, ITransientDependency
{
	private const CommunicationChannelType Channel = CommunicationChannelType.InApp;

	public bool Supports(string eventKey) => TransportNotificationEventKeys.IsStaffEvent(eventKey);

	public async Task<IReadOnlyList<NotificationRuntimeRecipient>> ResolveAsync(NotificationCurrentSource source, CancellationToken cancellationToken)
	{
		if (tenant.Id is not Guid tenantId || tenantId != source.TenantId || !Supports(source.Definition.EventKey)) return [];
		var selected = source.CapturedRecipients.Intersect(source.CurrentRecipients).ToArray();
		var people = (await projection.LoadAsync(tenantId, selected, cancellationToken)).Staff
			.ToDictionary(x => (x.UserId, x.EmployeeId));
		return source.CapturedRecipients.Select(recipient =>
		{
			if (!selected.Contains(recipient) || recipient.UserId is not Guid userId ||
				!people.TryGetValue((userId, recipient.EmployeeId), out var staff) || !staff.IsActive)
				return new NotificationRuntimeRecipient(recipient, recipient, Channel, NotificationErrorCodes.RecipientIneligible);
			return new NotificationRuntimeRecipient(recipient, recipient, Channel, null,
				AcademicNotificationRecipientRevision.ForStaff(staff), userId.ToString("N"), staff.DisplayName);
		}).ToArray();
	}
}
