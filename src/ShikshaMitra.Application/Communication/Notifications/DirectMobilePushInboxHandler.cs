using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities.Events;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EventBus;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication.Notifications;

public sealed class DirectMobilePushInboxHandler(FcmConfiguration configuration, ICurrentTenant tenant,
	IRepository<MobilePushSubscription, Guid> subscriptions, IRepository<DirectMobilePushDelivery, Guid> deliveries,
	IAsyncQueryableExecuter queries, IGuidGenerator guids)
	: ILocalEventHandler<EntityCreatedEventData<NotificationInboxItem>>, ITransientDependency
{
	public async Task HandleEventAsync(EntityCreatedEventData<NotificationInboxItem> eventData)
	{
		var item = eventData.Entity;
		if (item.DispatchId.HasValue || item.TenantId is not Guid tenantId || tenant.Id != tenantId ||
			configuration.Read(tenantId, item.UserId, item.SourceType) == null) return;
		var targets = await queries.ToListAsync((await subscriptions.GetQueryableAsync()).Where(x =>
			x.TenantId == tenantId && x.UserId == item.UserId && x.IsEnabled && !x.IsDeleted).Select(x => x.Id));
		if (targets.Count == 0) return;
		var existing = await queries.ToListAsync((await deliveries.GetQueryableAsync()).Where(x =>
			x.TenantId == tenantId && x.InboxItemId == item.Id).Select(x => x.SubscriptionId));
		foreach (var subscriptionId in targets.Except(existing))
			await deliveries.InsertAsync(new DirectMobilePushDelivery(guids.Create(), tenantId, item.Id, subscriptionId, DateTimeOffset.UtcNow));
	}
}
