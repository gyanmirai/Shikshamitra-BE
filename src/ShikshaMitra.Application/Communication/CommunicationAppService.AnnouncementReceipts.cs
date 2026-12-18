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

		var sentAttempts = await GetSentCommunicationAttemptsAsync();
		summary.EmailSentCount = await AsyncExecuter.CountAsync(sentAttempts
			.Where(attempt => attempt.CampaignId == campaign.Id && attempt.Channel == CommunicationChannelType.Email &&
				attempt.Destination.Trim() != string.Empty)
			.Select(attempt => attempt.Destination.Trim().ToLower()).Distinct());
		return summary;
	}
}
