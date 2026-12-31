using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Communication.Notifications;

public sealed class MobilePushDispatchTargets(FcmConfiguration configuration, IRepository<MobilePushSubscription, Guid> subscriptions,
	IRepository<NotificationInboxItem, Guid> inbox, IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<bool> IsAvailableAsync(Guid tenantId, NotificationIntent intent, NotificationDispatchPayload payload,
		CancellationToken cancellationToken)
	{
		if (payload.Recipient.UserId is not Guid user || payload.InboxItemId is not Guid inboxId ||
			!Guid.TryParseExact(payload.Destination, "N", out var device) || configuration.Read(tenantId, user, intent.EventKey) == null) return false;
		return await FindAsync(tenantId, user, device, cancellationToken) != null &&
			await queries.AnyAsync((await inbox.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.Id == inboxId &&
				x.UserId == user && x.SourceId == intent.SourceId && x.SourceType == intent.SourceType && !x.IsDeleted), cancellationToken);
	}

	internal async Task<MobilePushSubscription?> FindAsync(Guid tenantId, Guid userId, Guid id, CancellationToken cancellationToken) =>
		await queries.FirstOrDefaultAsync((await subscriptions.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
			x.UserId == userId && x.Id == id && x.IsEnabled && !x.IsDeleted), cancellationToken);
}
