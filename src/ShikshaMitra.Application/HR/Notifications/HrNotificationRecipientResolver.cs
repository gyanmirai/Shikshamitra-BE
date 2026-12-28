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

namespace ShikshaMitra.HR.Notifications;

[RemoteService(false), ExposeServices(typeof(INotificationRuntimeRecipientResolver))]
public sealed class HrNotificationRecipientResolver(ICurrentTenant tenant, IAcademicNotificationRecipientProjection projection)
	: INotificationRuntimeRecipientResolver, ITransientDependency
{
	public bool Supports(string eventKey) => HrNotificationEventKeys.Contains(eventKey);

	public async Task<IReadOnlyList<NotificationRuntimeRecipient>> ResolveAsync(NotificationCurrentSource source, CancellationToken cancellationToken)
	{
		if (tenant.Id is not Guid tenantId || tenantId != source.TenantId || !Supports(source.Definition.EventKey)) return [];
		var current = source.CurrentRecipients.ToHashSet();
		var selected = source.CapturedRecipients.Where(current.Contains).ToArray();
		var accounts = selected.Length == 0 ? [] : (await projection.LoadAsync(tenantId, selected, cancellationToken)).Staff
			.ToDictionary(x => x.UserId);
		return source.CapturedRecipients.SelectMany(recipient => source.Runtime.Configuration.Channels.Select(channel =>
		{
			if (!current.Contains(recipient) || recipient.UserId is not Guid userId ||
				!accounts.TryGetValue(userId, out var account) || !account.IsActive)
				return new NotificationRuntimeRecipient(recipient, recipient, channel, NotificationErrorCodes.RecipientIneligible);
			return new NotificationRuntimeRecipient(recipient, recipient, channel,
				AcademicNotificationFamilyRecipients.ChannelExclusion(channel, account.Email, account.Phone, account: true),
				AcademicNotificationRecipientRevision.ForStaff(account),
				channel == CommunicationChannelType.InApp ? userId.ToString("N")
					: AcademicNotificationFamilyRecipients.Destination(channel, account.Email, account.Phone), account.DisplayName);
		})).ToArray();
	}
}
