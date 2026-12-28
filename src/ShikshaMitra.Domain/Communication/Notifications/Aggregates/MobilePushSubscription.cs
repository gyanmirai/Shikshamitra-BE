using System;
using Volo.Abp.Auditing;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication.Notifications;

[DisableAuditing]
public class MobilePushSubscription : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid UserId { get; private set; }
	public Guid InstallationId { get; private set; }
	public string ProtectedToken { get; private set; } = string.Empty;
	public bool IsEnabled { get; private set; }
	public DateTimeOffset LastActivityAt { get; private set; }

	protected MobilePushSubscription() { }

	public MobilePushSubscription(Guid id, Guid tenantId, Guid userId, Guid installationId, string protectedToken, DateTimeOffset now) : base(id)
	{
		TenantId = tenantId;
		UserId = userId;
		InstallationId = installationId;
		Register(protectedToken, now);
	}

	public void Register(string protectedToken, DateTimeOffset now)
	{
		ProtectedToken = NotificationDataGuard.Text(protectedToken, nameof(protectedToken), 8192);
		LastActivityAt = now.ToUniversalTime();
		IsEnabled = true;
	}

	public void Disable() => IsEnabled = false;
}
