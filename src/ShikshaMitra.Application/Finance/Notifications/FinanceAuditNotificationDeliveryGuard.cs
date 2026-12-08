using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Finance.Notifications;

public sealed class FinanceAuditNotificationDeliveryGuard(NotificationIntentSourceReader sources,
	IEnumerable<INotificationRuntimeRecipientResolver> resolvers) : ITransientDependency
{
	public async Task<bool> CanDeliverAsync(NotificationIntent intent, NotificationRecipientRefDto recipient,
		DateTimeOffset now, CancellationToken cancellationToken)
	{
		var resolver = resolvers.SingleOrDefault(x => x.Supports(intent.EventKey));
		if (resolver == null) return false;
		var source = await sources.LoadAsync(intent, now, cancellationToken);
		if (source.ExclusionCode != null) return false;
		var resolved = await resolver.ResolveAsync(source, cancellationToken);
		return resolved.Any(x => x.IsEligible && x.Channel == CommunicationChannelType.InApp && x.Recipient == recipient);
	}
}
