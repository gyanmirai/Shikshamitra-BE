using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Communication.Settings;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<CommunicationCampaign> CommunicationCampaigns => Set<CommunicationCampaign>();
	public DbSet<SchoolSchedule> SchoolSchedules => Set<SchoolSchedule>();
	public DbSet<FamilySuggestion> FamilySuggestions => Set<FamilySuggestion>();
	public DbSet<FamilyAppointment> FamilyAppointments => Set<FamilyAppointment>();
	public DbSet<CommunicationPriority> CommunicationPriorities => Set<CommunicationPriority>();
	public DbSet<CommunicationTemplate> CommunicationTemplates => Set<CommunicationTemplate>();
	public DbSet<ChannelProviderSetting> CommunicationChannelProviderSettings => Set<ChannelProviderSetting>();
	public DbSet<ConsentRecord> CommunicationConsentRecords => Set<ConsentRecord>();
	public DbSet<CommunicationRecipientSnapshot> CommunicationRecipientSnapshots => Set<CommunicationRecipientSnapshot>();
	public DbSet<DeliveryAttempt> CommunicationDeliveryAttempts => Set<DeliveryAttempt>();
	public DbSet<CommunicationReply> CommunicationReplies => Set<CommunicationReply>();
	public DbSet<UsageLedgerEntry> CommunicationUsageLedgerEntries => Set<UsageLedgerEntry>();
	public DbSet<CommunicationApprovalRule> CommunicationApprovalRules => Set<CommunicationApprovalRule>();

	protected override void UpdateConcurrencyStamp(EntityEntry entry)
	{
		if (entry.State == EntityState.Modified && entry.Entity is (NotificationDispatch or NotificationIntent or NotificationRule or NotificationScheduleCursor))
		{
			var stamp = entry.Property(nameof(IHasConcurrencyStamp.ConcurrencyStamp));
			// The aggregate can rotate the stamp before saving. EF must compare the value loaded with the row.
			if (!Equals(stamp.OriginalValue, stamp.CurrentValue)) return;
		}
		base.UpdateConcurrencyStamp(entry);
	}
}
