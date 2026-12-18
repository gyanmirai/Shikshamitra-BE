using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication;

[RemoteService(false)]
public sealed class AnnouncementInboxDelivery(SchoolScheduleAccounts accounts, IRepository<NotificationInboxItem, Guid> inbox,
	ICurrentTenant tenant, IGuidGenerator guids) : ITransientDependency
{
	internal const string ProviderName = "Internal";

	internal async Task<Dictionary<Guid, SchoolScheduleInvitee>> ResolveAsync(
		IEnumerable<CommunicationRecipientSnapshot> recipients)
	{
		if (tenant.Id is not Guid tenantId) return [];
		var eligible = recipients.Where(row => row.TenantId == tenantId && row.IsEligible).ToList();
		if (eligible.Count == 0) return [];
		var resolved = await accounts.ResolveAsync(eligible, optional: false);
		var active = await accounts.GetActiveInboxAccountsAsync(resolved);
		return eligible.Zip(resolved)
			.Where(pair => pair.Second.UserId is Guid userId && active.TryGetValue(userId, out var verified) &&
				(!pair.Second.PortalStudentId.HasValue || verified))
			.ToDictionary(pair => pair.First.Id, pair => pair.Second);
	}

	internal async Task<CommunicationSendResult> SendAsync(CommunicationCampaign campaign, SchoolScheduleInvitee recipient,
		AnnouncementFormatPreviewDto rendered)
	{
		if (tenant.Id is not Guid tenantId || campaign.TenantId != tenantId || recipient.UserId is not Guid userId)
			throw new BusinessException(NotificationErrorCodes.RecipientIneligible);
		var item = NotificationInboxItem.ForAnnouncement(guids.Create(), tenantId, userId, campaign.Id,
			rendered.Subject ?? campaign.Title, rendered.Body, recipient.PortalStudentId, recipient.PortalAccountType);
		await inbox.InsertAsync(item);
		return new CommunicationSendResult
		{
			Status = CommunicationDeliveryStatus.Delivered,
			ProviderMessageId = $"inbox:{item.Id:N}",
			SentAt = DateTimeOffset.UtcNow,
			EstimatedCost = 0
		};
	}
}
