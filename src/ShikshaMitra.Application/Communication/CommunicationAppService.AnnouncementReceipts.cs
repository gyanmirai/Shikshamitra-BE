using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private async Task<AnnouncementReceiptSummaryDto> GetAnnouncementReceiptSummaryAsync(CommunicationCampaign campaign)
	{
		var summary = new AnnouncementReceiptSummaryDto { RecipientCount = campaign.RecipientCount };
		var tenantId = CurrentTenant.Id;
		var inbox = LazyServiceProvider.LazyGetRequiredService<IRepository<NotificationInboxItem, Guid>>();
		var inboxQuery = (await inbox.GetQueryableAsync()).Where(item => item.TenantId == tenantId &&
			item.SourceType == NotificationInboxItem.AnnouncementSource && item.SourceId == campaign.Id);
		var receipts = await AsyncExecuter.FirstOrDefaultAsync(inboxQuery.GroupBy(item => item.SourceId)
			.Select(group => new
			{
				Sent = group.Select(item => item.UserId).Distinct().Count(),
				Read = group.Where(item => item.ReadAt.HasValue).Select(item => item.UserId).Distinct().Count(),
				Acknowledged = group.Where(item => item.AcknowledgedAt.HasValue).Select(item => item.UserId).Distinct().Count()
			}));
		summary.InAppSentCount = receipts?.Sent ?? 0;
		summary.ReadCount = receipts?.Read ?? 0;
		summary.AcknowledgedCount = receipts?.Acknowledged ?? 0;

		var attempts = await _deliveryAttemptRepository.GetQueryableAsync();
		var channelCounts = await AsyncExecuter.ToListAsync(attempts.Where(attempt =>
			attempt.TenantId == tenantId && attempt.CampaignId == campaign.Id)
			.GroupBy(attempt => attempt.Channel)
			.Select(group => new AnnouncementChannelDeliveryCountDto
			{
				Channel = group.Key,
				SentCount = group.Where(attempt => attempt.Status == CommunicationDeliveryStatus.Sent ||
					attempt.Status == CommunicationDeliveryStatus.Delivered || attempt.Status == CommunicationDeliveryStatus.Read ||
					attempt.Status == CommunicationDeliveryStatus.Replied || attempt.Status == CommunicationDeliveryStatus.Acknowledged)
					.Select(attempt => attempt.Destination.Trim().ToLower()).Distinct().Count(),
				FailedCount = group.Where(attempt => attempt.Status == CommunicationDeliveryStatus.Failed ||
					attempt.Status == CommunicationDeliveryStatus.Bounced || attempt.Status == CommunicationDeliveryStatus.Skipped ||
					attempt.Status == CommunicationDeliveryStatus.UnknownAcceptance)
					.Select(attempt => attempt.Destination.Trim().ToLower()).Distinct().Count(),
				QueuedCount = group.Where(attempt => attempt.Status == CommunicationDeliveryStatus.Queued)
					.Select(attempt => attempt.Destination.Trim().ToLower()).Distinct().Count()
			}));
		summary.ChannelDeliveryCounts = channelCounts;
		summary.EmailSentCount = channelCounts.FirstOrDefault(row => row.Channel == CommunicationChannelType.Email)?.SentCount ?? 0;
		return summary;
	}
}
