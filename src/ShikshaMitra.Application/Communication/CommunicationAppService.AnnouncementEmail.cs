using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Communication;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Data;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private const string AnnouncementEmailInProgress = "SMTP_SEND_IN_PROGRESS";
	private const string AnnouncementEmailPayloadProperty = "AnnouncementEmailPayload";
	private const string AnnouncementEmailClaimUntilProperty = "AnnouncementEmailClaimUntil";
	private const string AnnouncementEmailRetryAtProperty = "AnnouncementEmailRetryAt";

	private CommunicationSendResult AddQueuedAnnouncementEmail(List<AnnouncementEmailDeliveryReference> deliveries,
		CommunicationCampaign campaign,
		DeliveryAttempt attempt, CommunicationSendRequest request, bool includeDocuments)
	{
		if (campaign.TenantId is not Guid tenantId) throw new BusinessException("Communication:AnnouncementAudienceUnreachable");
		attempt.SetProperty(AnnouncementEmailPayloadProperty, Serialize(new AnnouncementEmailDeliveryArgs(tenantId,
			campaign.Id, attempt.Id, request.Subject, request.Body, request.LinkUrl, request.LanguageCode, includeDocuments, CurrentUser.Id, request.HtmlBody)));
		deliveries.Add(new AnnouncementEmailDeliveryReference(tenantId, campaign.Id, attempt.Id, attempt.AttemptNumber));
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
		AnnouncementEmailDeliveryArgs args;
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
					if (ReadAnnouncementEmailTimestamp(attempt, AnnouncementEmailClaimUntilProperty) is { } claimUntil &&
						claimUntil > DateTimeOffset.UtcNow)
						throw new InvalidOperationException("Announcement email delivery is already claimed. Retry after the claim expires.");

					attempt.Status = CommunicationDeliveryStatus.UnknownAcceptance;
					attempt.ErrorCode = SmtpCommunicationChannelGateway.AcceptanceUnconfirmed;
					attempt.ErrorMessage = "Email acceptance could not be confirmed after delivery was interrupted.";
					attempt.RemoveProperty(AnnouncementEmailPayloadProperty);
					attempt.RemoveProperty(AnnouncementEmailClaimUntilProperty);
					attempt.RemoveProperty(AnnouncementEmailRetryAtProperty);
					await _deliveryAttemptRepository.UpdateAsync(attempt, autoSave: true);
				}
				await RefreshAnnouncementEmailOutcomeAsync(campaign!);
				await unit.CompleteAsync();
				return;
			}
			if (attempt.Status != CommunicationDeliveryStatus.Queued) return;
			if (campaign!.Status == CommunicationCampaignStatus.Cancelled)
			{
				MarkAttemptSkipped(attempt, "ANNOUNCEMENT_DELIVERY_ENDED", "The announcement was removed.");
				attempt.RemoveProperty(AnnouncementEmailPayloadProperty);
				attempt.RemoveProperty(AnnouncementEmailRetryAtProperty);
				await _deliveryAttemptRepository.UpdateAsync(attempt, autoSave: true);
				await RefreshAnnouncementEmailOutcomeAsync(campaign);
				await unit.CompleteAsync();
				return;
			}
			var payload = legacyPayload ?? Deserialize<AnnouncementEmailDeliveryArgs?>(attempt.GetProperty<string>(AnnouncementEmailPayloadProperty), null);
			if (payload == null || payload.TenantId != reference.TenantId || payload.AnnouncementId != reference.AnnouncementId ||
				payload.AttemptId != reference.AttemptId)
			{
				MarkAttemptSkipped(attempt, "ANNOUNCEMENT_EMAIL_PAYLOAD_MISSING", "The queued email content is unavailable.");
				attempt.RemoveProperty(AnnouncementEmailPayloadProperty);
				attempt.RemoveProperty(AnnouncementEmailRetryAtProperty);
				await _deliveryAttemptRepository.UpdateAsync(attempt, autoSave: true);
				await RefreshAnnouncementEmailOutcomeAsync(campaign);
				await unit.CompleteAsync();
				return;
			}
			args = payload;
			var now = DateTimeOffset.UtcNow;
			var automaticRetry = attempt.ExtraProperties.ContainsKey(AnnouncementEmailRetryAtProperty);
			if (automaticRetry)
			{
				var retryAt = ReadAnnouncementEmailTimestamp(attempt, AnnouncementEmailRetryAtProperty);
				if (!retryAt.HasValue || campaign.DueAt <= now || !campaign.DueAt.HasValue)
				{
					// The provider's previous rejection remains the useful failure reason.
					attempt.Status = CommunicationDeliveryStatus.Failed;
					attempt.RemoveProperty(AnnouncementEmailPayloadProperty);
					attempt.RemoveProperty(AnnouncementEmailRetryAtProperty);
					await _deliveryAttemptRepository.UpdateAsync(attempt, autoSave: true);
					await RefreshAnnouncementEmailOutcomeAsync(campaign);
					await unit.CompleteAsync();
					return;
				}
				if (retryAt.Value > now)
				{
					await EnqueueAnnouncementEmailRetryAsync(reference, retryAt.Value - now);
					await unit.CompleteAsync();
					return;
				}
				if (!await IsAnnouncementEmailRetryStillAllowedAsync(campaign, attempt, args.RequestedBy))
				{
					MarkAttemptSkipped(attempt, "ANNOUNCEMENT_EMAIL_RETRY_UNAVAILABLE",
						"The email channel or recipient is no longer available. Review the recipient and email settings before retrying.");
					attempt.RemoveProperty(AnnouncementEmailPayloadProperty);
					attempt.RemoveProperty(AnnouncementEmailRetryAtProperty);
					await _deliveryAttemptRepository.UpdateAsync(attempt, autoSave: true);
					await RefreshAnnouncementEmailOutcomeAsync(campaign);
					await unit.CompleteAsync();
					return;
				}
			}
			var documents = args.IncludeDocuments
				? Deserialize(campaign.AttachmentsJson, new List<CommunicationAttachmentDto>()) : [];
			try
			{
				var body = args.Body;
				if (args.HtmlBody == null && attempt.RecipientSnapshotId is { } recipientId &&
					await _recipientSnapshotRepository.FindAsync(recipientId) is { } recipient && recipient.CampaignId == campaign.Id)
				{
					var presentation = RecipientPresentation.For(recipient);
					foreach (var greeting in new[] { $"Hello {recipient.DisplayName},", $"Dear {recipient.DisplayName}," })
						if (body.StartsWith(greeting, StringComparison.Ordinal)) { body = body[greeting.Length..].TrimStart(); break; }
					var regarding = recipient.RecipientType == "ParentGuardian" ? presentation.Regarding(new Dictionary<string, string>
					{
						["student_class"] = recipient.GetProperty<string>("AnnouncementClass") ?? "",
						["student_division"] = recipient.GetProperty<string>("AnnouncementDivision") ?? ""
					}) : "";
					body = $"Dear {presentation.Name},\n\n" + (regarding.Length > 0 ? regarding + "\n\n" : "") + body;
				}
				if (args.HtmlBody == null && !string.IsNullOrWhiteSpace(args.LinkUrl)) body += "\n\n" + args.LinkUrl;
				request = new CommunicationSendRequest
				{
					CampaignId = campaign.Id, RecipientSnapshotId = attempt.RecipientSnapshotId,
					Channel = CommunicationChannelType.Email, ProviderName = attempt.ProviderName ?? "SMTP",
					Destination = attempt.Destination, Subject = args.Subject, Body = body, LinkUrl = args.LinkUrl,
					HtmlBody = args.HtmlBody ?? AnnouncementFormatRenderer.EmailHtml(body, AnnouncementDocumentLinks(documents)),
					Attachments = await LoadAnnouncementEmailDocumentsAsync(documents),
					AnnouncementDueAt = automaticRetry && campaign.DueAt < now.AddMinutes(5)
						? campaign.DueAt : now.AddMinutes(5),
					LanguageCode = args.LanguageCode, AttemptNumber = attempt.AttemptNumber
				};
			}
			catch (Exception error) when (error is BusinessException or UserFriendlyException)
			{
				MarkAttemptSkipped(attempt, "ANNOUNCEMENT_ATTACHMENT_UNAVAILABLE", "An announcement attachment is unavailable.");
				attempt.RemoveProperty(AnnouncementEmailPayloadProperty);
				attempt.RemoveProperty(AnnouncementEmailRetryAtProperty);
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
			var acceptanceUnconfirmed = attempt.Status == CommunicationDeliveryStatus.UnknownAcceptance && attempt.ErrorCode == SmtpCommunicationChannelGateway.AcceptanceUnconfirmed;
			if (!stillClaimed && !acceptanceUnconfirmed) return;
			attempt.Status = result.ErrorCode == SmtpCommunicationChannelGateway.AcceptanceUnconfirmed ? CommunicationDeliveryStatus.UnknownAcceptance : result.Status;
			attempt.ErrorCode = result.ErrorCode;
			attempt.ErrorMessage = result.ErrorMessage;
			attempt.ProviderMessageId = result.ProviderMessageId;
			attempt.SentAt = result.SentAt;
			attempt.EstimatedCost = result.EstimatedCost;
			attempt.CurrencyCode = result.CurrencyCode;
			attempt.RemoveProperty(AnnouncementEmailClaimUntilProperty);
			attempt.RemoveProperty(AnnouncementEmailRetryAtProperty);
			var now = DateTimeOffset.UtcNow;
			var retryRequestedBy = args.RequestedBy ?? (reference.AttemptNumber == 1 ? attempt.CreatorId : null);
			var retryDelay = stillClaimed && result.Status == CommunicationDeliveryStatus.Failed &&
				campaign!.Status != CommunicationCampaignStatus.Cancelled && retryRequestedBy.HasValue
				? AnnouncementEmailRetryPolicy.GetDelay(result.ErrorCode, attempt.AttemptNumber, attempt.Id, now, campaign.DueAt)
				: null;
			if (retryDelay.HasValue)
			{
				RecordAnnouncementRetryHistory(attempt, now, null);
				attempt.AttemptNumber++;
				attempt.Status = CommunicationDeliveryStatus.Queued;
				attempt.QueuedAt = now;
				attempt.SetProperty(AnnouncementEmailPayloadProperty, Serialize(args with
				{
					RequestedBy = retryRequestedBy
				}));
				attempt.SetProperty(AnnouncementEmailRetryAtProperty, now.Add(retryDelay.Value).ToString("O", CultureInfo.InvariantCulture));
				await EnqueueAnnouncementEmailRetryAsync(reference with { AttemptNumber = attempt.AttemptNumber }, retryDelay.Value);
			}
			else
				attempt.RemoveProperty(AnnouncementEmailPayloadProperty);
			await _deliveryAttemptRepository.UpdateAsync(attempt, autoSave: true);
			await RefreshAnnouncementEmailOutcomeAsync(campaign!);
			await unit.CompleteAsync();
			if (result.Status is CommunicationDeliveryStatus.Failed or CommunicationDeliveryStatus.UnknownAcceptance)
				Logger.LogWarning("Announcement email rejected or unconfirmed. TenantId={TenantId}, CampaignId={CampaignId}, AttemptId={AttemptId}, AttemptNumber={AttemptNumber}, ErrorCode={ErrorCode}, AutomaticRetryScheduled={AutomaticRetryScheduled}",
					reference.TenantId, reference.AnnouncementId, reference.AttemptId, reference.AttemptNumber,
					result.ErrorCode, retryDelay.HasValue);
		}
	}

	private static DateTimeOffset? ReadAnnouncementEmailTimestamp(DeliveryAttempt attempt, string property)
	{
		if (!attempt.ExtraProperties.TryGetValue(property, out var value)) return null;
		// ABP may deserialize an ISO timestamp in ExtraProperties as a date object.
		return value switch
		{
			DateTimeOffset timestamp => timestamp,
			DateTime timestamp => new DateTimeOffset(timestamp.Kind == DateTimeKind.Unspecified
				? DateTime.SpecifyKind(timestamp, DateTimeKind.Utc) : timestamp),
			string timestamp when DateTimeOffset.TryParseExact(timestamp, "O", CultureInfo.InvariantCulture,
				DateTimeStyles.None, out var parsed) => parsed,
			JsonElement { ValueKind: JsonValueKind.String } element when element.TryGetDateTimeOffset(out var parsed) => parsed,
			_ => null
		};
	}

	private async Task EnqueueAnnouncementEmailRetryAsync(AnnouncementEmailDeliveryReference reference, TimeSpan delay)
	{
		var jobs = LazyServiceProvider.LazyGetRequiredService<IBackgroundJobManager>();
		await jobs.EnqueueAsync(new AnnouncementEmailBatchArgs([reference]), delay: delay);
	}

	private async Task<bool> IsAnnouncementEmailRetryStillAllowedAsync(CommunicationCampaign campaign, DeliveryAttempt attempt,
		Guid? requestedBy)
	{
		if (!requestedBy.HasValue || !attempt.RecipientSnapshotId.HasValue ||
			!(await ReadNotificationChannelsAsync()).Contains(CommunicationChannelType.Email))
			return false;

		var provider = await CommunicationEmail.FindProviderAsync();
		if (provider == null || !string.Equals(provider.ProviderName, attempt.ProviderName, StringComparison.OrdinalIgnoreCase))
			return false;

		var recipient = await _recipientSnapshotRepository.FindAsync(attempt.RecipientSnapshotId.Value);
		if (recipient == null || recipient.TenantId != campaign.TenantId || recipient.CampaignId != campaign.Id ||
			!recipient.IsEligible)
			return false;

		var users = LazyServiceProvider.LazyGetRequiredService<IdentityUserManager>();
		var user = await users.FindByIdAsync(requestedBy.Value.ToString());
		if (user is not { IsActive: true } || user.TenantId != campaign.TenantId) return false;

		var principals = LazyServiceProvider.LazyGetRequiredService<IUserClaimsPrincipalFactory<IdentityUser>>();
		using var actor = LazyServiceProvider.LazyGetRequiredService<ICurrentPrincipalAccessor>().Change(await principals.CreateAsync(user));
		if (CurrentUser.Id != requestedBy.Value) return false;
		try
		{
			await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.Send);
			await RequireSelectedCampaignAcademicYearAsync(campaign, campaign.AcademicYearId);
			var audience = Deserialize(campaign.AudienceDefinitionJson, new CommunicationAudienceDefinitionDto());
			var current = await ResolveAcademicAudienceAsync(campaign.Id, audience, campaign.AcademicYearId, includeEmailAudience: true);
			if (current.BlockingIssues.Count > 0) return false;
			var matching = MatchAnnouncementEmailRetryRecipient(recipient, attempt.Destination, current.Recipients);
			if (matching == null) return false;
			return !provider.ConsentRequired ||
				await HasOptedInConsentAsync(matching, CommunicationChannelType.Email, attempt.Destination);
		}
		catch (AbpAuthorizationException)
		{
			return false;
		}
	}

	internal static CommunicationRecipientSnapshot? MatchAnnouncementEmailRetryRecipient(CommunicationRecipientSnapshot snapshot,
		string destination, IEnumerable<CommunicationRecipientSnapshot> currentRecipients)
	{
		var identity = snapshot.RecipientId ?? snapshot.UserId;
		if (!identity.HasValue) return null;
		var matching = currentRecipients.Where(row => row.RecipientType == snapshot.RecipientType &&
			(row.RecipientId ?? row.UserId) == identity && row.IsEligible &&
			(snapshot.RecipientType != "ParentGuardian" || row.DisplayName == snapshot.DisplayName)).ToList();
		return matching.Count == 1 && string.Equals(ResolveAnnouncementDestination(matching[0], CommunicationChannelType.Email),
			destination, StringComparison.OrdinalIgnoreCase) ? matching[0] : null;
	}

	private static bool IsValidAnnouncementEmail(AnnouncementEmailDeliveryReference args, CommunicationCampaign? campaign, DeliveryAttempt? attempt) =>
		campaign != null && campaign.TenantId == args.TenantId && IsManualAnnouncement(campaign) && campaign.PublishedAt.HasValue &&
		attempt != null && attempt.TenantId == args.TenantId && attempt.CampaignId == campaign.Id && attempt.Channel == CommunicationChannelType.Email && attempt.AttemptNumber == args.AttemptNumber;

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
