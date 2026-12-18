using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Data;
using Volo.Abp.Uow;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private const string AnnouncementEmailInProgress = "SMTP_SEND_IN_PROGRESS";
	private const string AnnouncementEmailPayloadProperty = "AnnouncementEmailPayload";
	private const string AnnouncementEmailClaimUntilProperty = "AnnouncementEmailClaimUntil";

	private static CommunicationSendResult AddQueuedAnnouncementEmail(List<AnnouncementEmailDeliveryReference> deliveries,
		CommunicationCampaign campaign,
		DeliveryAttempt attempt, CommunicationSendRequest request, bool includeDocuments)
	{
		if (campaign.TenantId is not Guid tenantId) throw new BusinessException("Communication:AnnouncementAudienceUnreachable");
		attempt.SetProperty(AnnouncementEmailPayloadProperty, Serialize(new AnnouncementEmailDeliveryArgs(tenantId,
			campaign.Id, attempt.Id, request.Subject, request.Body, request.LinkUrl, request.LanguageCode, includeDocuments)));
		deliveries.Add(new AnnouncementEmailDeliveryReference(tenantId, campaign.Id, attempt.Id));
		return new CommunicationSendResult { Status = CommunicationDeliveryStatus.Queued, EstimatedCost = 0 };
	}

	private async Task EnqueueAnnouncementEmailBatchesAsync(List<AnnouncementEmailDeliveryReference> deliveries)
	{
		if (deliveries.Count == 0) return;
		var jobs = LazyServiceProvider.LazyGetRequiredService<IBackgroundJobManager>();
		foreach (var batch in AnnouncementEmailBatchArgs.CreateBatches(deliveries))
			await jobs.EnqueueAsync(batch);
	}

	internal async Task DispatchAnnouncementEmailAsync(AnnouncementEmailDeliveryReference reference,
		AnnouncementEmailDeliveryArgs? legacyPayload = null)
	{
		var units = LazyServiceProvider.LazyGetRequiredService<IUnitOfWorkManager>();
		CommunicationSendRequest request;
		// Claim and commit before contacting SMTP. A crash or duplicate job must not resend an
		// email whose acceptance is uncertain. In-app delivery has already committed separately.
		using (var unit = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true))
		{
			await LockAnnouncementPublicationAsync(reference.AnnouncementId);
			var campaign = await _campaignRepository.FindAsync(reference.AnnouncementId);
			var attempt = await _deliveryAttemptRepository.FindAsync(reference.AttemptId);
			if (!IsValidAnnouncementEmail(reference, campaign, attempt)) return;
			if (attempt!.Status == CommunicationDeliveryStatus.UnknownAcceptance ||
				attempt.Status == CommunicationDeliveryStatus.Queued && attempt.ErrorCode == AnnouncementEmailInProgress)
			{
				// A recovered job cannot prove whether a previously claimed SMTP send was accepted.
				if (attempt.ErrorCode == AnnouncementEmailInProgress)
				{
					if (DateTimeOffset.TryParseExact(attempt.GetProperty<string>(AnnouncementEmailClaimUntilProperty), "O",
						CultureInfo.InvariantCulture, DateTimeStyles.None, out var claimUntil) && claimUntil > DateTimeOffset.UtcNow)
						throw new InvalidOperationException("Announcement email delivery is already claimed. Retry after the claim expires.");

					attempt.Status = CommunicationDeliveryStatus.UnknownAcceptance;
					attempt.ErrorCode = "SMTP_SEND_UNCONFIRMED";
					attempt.ErrorMessage = "Email acceptance could not be confirmed after delivery was interrupted.";
					attempt.RemoveProperty(AnnouncementEmailPayloadProperty);
					attempt.RemoveProperty(AnnouncementEmailClaimUntilProperty);
					await _deliveryAttemptRepository.UpdateAsync(attempt, autoSave: true);
				}
				await RefreshAnnouncementEmailOutcomeAsync(campaign!);
				await unit.CompleteAsync();
				return;
			}
			if (attempt.Status != CommunicationDeliveryStatus.Queued) return;
			if (campaign!.Status == CommunicationCampaignStatus.Cancelled || campaign.DueAt <= DateTimeOffset.UtcNow)
			{
				MarkAttemptSkipped(attempt, "ANNOUNCEMENT_DELIVERY_ENDED", "The announcement was removed or its delivery window ended.");
				attempt.RemoveProperty(AnnouncementEmailPayloadProperty);
				await _deliveryAttemptRepository.UpdateAsync(attempt, autoSave: true);
				await RefreshAnnouncementEmailOutcomeAsync(campaign);
				await unit.CompleteAsync();
				return;
			}
			var args = legacyPayload ?? Deserialize<AnnouncementEmailDeliveryArgs?>(attempt.GetProperty<string>(AnnouncementEmailPayloadProperty), null);
			if (args == null || args.TenantId != reference.TenantId || args.AnnouncementId != reference.AnnouncementId ||
				args.AttemptId != reference.AttemptId)
			{
				MarkAttemptSkipped(attempt, "ANNOUNCEMENT_EMAIL_PAYLOAD_MISSING", "The queued email content is unavailable.");
				attempt.RemoveProperty(AnnouncementEmailPayloadProperty);
				await _deliveryAttemptRepository.UpdateAsync(attempt, autoSave: true);
				await RefreshAnnouncementEmailOutcomeAsync(campaign);
				await unit.CompleteAsync();
				return;
			}
			var documents = args.IncludeDocuments
				? Deserialize(campaign.AttachmentsJson, new List<CommunicationAttachmentDto>()) : [];
			try
			{
				request = new CommunicationSendRequest
				{
					CampaignId = campaign.Id, RecipientSnapshotId = attempt.RecipientSnapshotId,
					Channel = CommunicationChannelType.Email, ProviderName = attempt.ProviderName ?? "SMTP",
					Destination = attempt.Destination, Subject = args.Subject, Body = args.Body, LinkUrl = args.LinkUrl,
					Attachments = await LoadAnnouncementEmailDocumentsAsync(documents),
					AnnouncementDueAt = campaign.DueAt ?? DateTimeOffset.MaxValue,
					LanguageCode = args.LanguageCode, AttemptNumber = attempt.AttemptNumber
				};
			}
			catch (Exception error) when (error is BusinessException or UserFriendlyException)
			{
				MarkAttemptSkipped(attempt, "ANNOUNCEMENT_ATTACHMENT_UNAVAILABLE", "An announcement attachment is unavailable.");
				attempt.RemoveProperty(AnnouncementEmailPayloadProperty);
				await _deliveryAttemptRepository.UpdateAsync(attempt, autoSave: true);
				await RefreshAnnouncementEmailOutcomeAsync(campaign);
				await unit.CompleteAsync();
				return;
			}
			attempt.ErrorCode = AnnouncementEmailInProgress;
			attempt.ErrorMessage = null;
			attempt.SetProperty(AnnouncementEmailClaimUntilProperty, DateTimeOffset.UtcNow.AddMinutes(5).ToString("O", CultureInfo.InvariantCulture));
			await _deliveryAttemptRepository.UpdateAsync(attempt, autoSave: true);
			await unit.CompleteAsync();
		}

		var gateway = GetGateway(request.Channel, request.ProviderName);
		var result = gateway is QueueOnlyCommunicationChannelGateway
			? new CommunicationSendResult
			{
				Status = CommunicationDeliveryStatus.Failed, ErrorCode = "SMTP_PROVIDER_UNAVAILABLE",
				ErrorMessage = "The email provider is no longer available."
			}
			: await gateway.SendAsync(request);
		using (var unit = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true))
		{
			await LockAnnouncementPublicationAsync(reference.AnnouncementId);
			var campaign = await _campaignRepository.FindAsync(reference.AnnouncementId);
			var attempt = await _deliveryAttemptRepository.FindAsync(reference.AttemptId);
			if (!IsValidAnnouncementEmail(reference, campaign, attempt)) return;
			var stillClaimed = attempt!.Status == CommunicationDeliveryStatus.Queued && attempt.ErrorCode == AnnouncementEmailInProgress;
			var acceptanceUnconfirmed = attempt.Status == CommunicationDeliveryStatus.UnknownAcceptance && attempt.ErrorCode == "SMTP_SEND_UNCONFIRMED";
			if (!stillClaimed && !acceptanceUnconfirmed) return;
			attempt.Status = result.ErrorCode == "SMTP_SEND_UNCONFIRMED" ? CommunicationDeliveryStatus.UnknownAcceptance : result.Status;
			attempt.ErrorCode = result.ErrorCode;
			attempt.ErrorMessage = result.ErrorMessage;
			attempt.ProviderMessageId = result.ProviderMessageId;
			attempt.SentAt = result.SentAt;
			attempt.EstimatedCost = result.EstimatedCost;
			attempt.CurrencyCode = result.CurrencyCode;
			attempt.RemoveProperty(AnnouncementEmailPayloadProperty);
			attempt.RemoveProperty(AnnouncementEmailClaimUntilProperty);
			await _deliveryAttemptRepository.UpdateAsync(attempt, autoSave: true);
			await RefreshAnnouncementEmailOutcomeAsync(campaign!);
			await unit.CompleteAsync();
		}
	}

	private static bool IsValidAnnouncementEmail(AnnouncementEmailDeliveryReference args, CommunicationCampaign? campaign, DeliveryAttempt? attempt) =>
		campaign != null && campaign.TenantId == args.TenantId && IsManualAnnouncement(campaign) && campaign.PublishedAt.HasValue &&
		attempt != null && attempt.TenantId == args.TenantId && attempt.CampaignId == campaign.Id && attempt.Channel == CommunicationChannelType.Email;

	private async Task RefreshAnnouncementEmailOutcomeAsync(CommunicationCampaign campaign)
	{
		var query = await _deliveryAttemptRepository.GetQueryableAsync();
		var counts = await AsyncExecuter.ToListAsync(query.Where(attempt => attempt.CampaignId == campaign.Id)
			.GroupBy(attempt => new { attempt.Channel, attempt.Status })
			.Select(group => new { group.Key.Channel, group.Key.Status, Count = group.Count() }));
		campaign.QueuedCount = counts.Where(row => row.Status == CommunicationDeliveryStatus.Queued).Sum(row => row.Count);
		campaign.DeliveredCount = counts.Where(row => row.Status == CommunicationDeliveryStatus.Delivered).Sum(row => row.Count);
		campaign.FailedCount = counts.Where(row => CommunicationCampaignDeliveryStatusResolver.IsFailed(row.Status)).Sum(row => row.Count);
		if (campaign.Status != CommunicationCampaignStatus.Cancelled)
			campaign.Status = CommunicationCampaignDeliveryStatusResolver.Resolve(counts.SelectMany(row => Enumerable.Repeat(row.Status, row.Count)));
		await _campaignRepository.UpdateAsync(campaign);
		var ledgerQuery = await _usageLedgerRepository.GetQueryableAsync();
		var ledger = await AsyncExecuter.FirstOrDefaultAsync(ledgerQuery.Where(row =>
			row.CampaignId == campaign.Id && row.Channel == CommunicationChannelType.Email));
		if (ledger != null)
		{
			ledger.FailedCount = counts.Where(row => row.Channel == CommunicationChannelType.Email &&
				CommunicationCampaignDeliveryStatusResolver.IsFailed(row.Status)).Sum(row => row.Count);
			await _usageLedgerRepository.UpdateAsync(ledger);
		}
	}
}
