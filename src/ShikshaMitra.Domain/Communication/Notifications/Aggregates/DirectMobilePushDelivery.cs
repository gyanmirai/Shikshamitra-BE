using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication.Notifications;

public class DirectMobilePushDelivery : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid InboxItemId { get; private set; }
	public Guid SubscriptionId { get; private set; }
	public NotificationDispatchState Status { get; private set; }
	public int AttemptNumber { get; private set; }
	public DateTime NextAttemptAt { get; private set; }
	public DateTime ExpiresAt { get; private set; }
	public string? ProviderMessageId { get; private set; }
	public string? ErrorCode { get; private set; }

	protected DirectMobilePushDelivery() { }

	public DirectMobilePushDelivery(Guid id, Guid tenantId, Guid inboxItemId, Guid subscriptionId, DateTimeOffset now) : base(id)
	{
		TenantId = NotificationDataGuard.Identifier(tenantId, nameof(tenantId));
		InboxItemId = NotificationDataGuard.Identifier(inboxItemId, nameof(inboxItemId));
		SubscriptionId = NotificationDataGuard.Identifier(subscriptionId, nameof(subscriptionId));
		NextAttemptAt = now.UtcDateTime;
		ExpiresAt = now.AddDays(1).UtcDateTime;
	}

	public void Begin(DateTimeOffset now)
	{
		NotificationRuntimeGuard.State(Status == NotificationDispatchState.Pending && NextAttemptAt <= now.UtcDateTime && ExpiresAt > now.UtcDateTime);
		Status = NotificationDispatchState.Processing;
		AttemptNumber++;
		NextAttemptAt = now.AddMinutes(2).UtcDateTime;
	}

	public void Complete(NotificationDispatchState outcome, string? receipt, string? error, DateTimeOffset? retryAt = null)
	{
		NotificationRuntimeGuard.State(Status is NotificationDispatchState.Pending or NotificationDispatchState.Processing);
		Status = retryAt.HasValue ? NotificationDispatchState.Pending : outcome;
		ProviderMessageId = receipt;
		ErrorCode = error;
		if (retryAt.HasValue) NextAttemptAt = retryAt.Value.UtcDateTime;
	}
}
