using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Communication.Notifications;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<NotificationRule> NotificationRules => Set<NotificationRule>();
	public DbSet<CommunicationTemplateRevision> CommunicationTemplateRevisions => Set<CommunicationTemplateRevision>();
	public DbSet<WhatsAppTemplateBinding> WhatsAppTemplateBindings => Set<WhatsAppTemplateBinding>();
	public DbSet<NotificationIntent> NotificationIntents => Set<NotificationIntent>();
	public DbSet<NotificationDispatch> NotificationDispatches => Set<NotificationDispatch>();
	public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
	public DbSet<NotificationInboxItem> NotificationInboxItems => Set<NotificationInboxItem>();
	public DbSet<WebPushSubscription> WebPushSubscriptions => Set<WebPushSubscription>();
	public DbSet<MobilePushSubscription> MobilePushSubscriptions => Set<MobilePushSubscription>();
	public DbSet<DirectMobilePushDelivery> DirectMobilePushDeliveries => Set<DirectMobilePushDelivery>();
	public DbSet<NotificationScheduleCursor> NotificationScheduleCursors => Set<NotificationScheduleCursor>();
	public DbSet<NotificationProviderEvent> NotificationProviderEvents => Set<NotificationProviderEvent>();
	public DbSet<NotificationSendReview> NotificationSendReviews => Set<NotificationSendReview>();
}
