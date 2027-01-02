using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Uow;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private async Task PopulateAnnouncementDeliveryCountsAsync(IReadOnlyList<CommunicationCampaignDto> campaigns)
	{
		var ids = campaigns.Select(row => row.Id).ToArray();
		if (ids.Length == 0) return;
		var query = await _deliveryAttemptRepository.GetQueryableAsync();
		var counts = await AsyncExecuter.ToListAsync(query.Where(row => row.TenantId == CurrentTenant.Id &&
			Enumerable.Contains(ids, row.CampaignId)).GroupBy(row => new { row.CampaignId, row.Status })
			.Select(group => new { group.Key.CampaignId, group.Key.Status, Count = group.Count() }));
		var byCampaign = counts.ToLookup(row => row.CampaignId);
		foreach (var campaign in campaigns)
		{
			var rows = byCampaign[campaign.Id];
			campaign.SendingCount = rows.Where(row => row.Status == CommunicationDeliveryStatus.Queued).Sum(row => row.Count);
			campaign.AnnouncementFailedCount = rows.Where(row => CommunicationCampaignDeliveryStatusResolver.IsFailed(row.Status)).Sum(row => row.Count);
			campaign.SentCount = rows.Sum(row => row.Count) - campaign.SendingCount - campaign.AnnouncementFailedCount;
		}
	}

	private async Task<CommunicationCampaign> RequireAnnouncementDeliveryAccessAsync(Guid id, Guid academicYearId, bool retry)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.View);
		if (retry) await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.Send);
		var campaign = await _campaignRepository.GetAsync(id);
		if (!IsAnnouncementCampaign(campaign.CampaignType))
			throw new EntityNotFoundException(typeof(CommunicationCampaign), id);
		await RequireSelectedCampaignAcademicYearAsync(campaign, academicYearId);
		await RequireFamilyApplicationAsync(campaign, write: retry);
		await _notificationCompatibility.EnsureGenericWorkflowAsync(campaign.CampaignType, campaign.TemplateId);
		return campaign;
	}

	private static bool CanRetryAnnouncementAttempt(DeliveryAttempt attempt) =>
		attempt.Status is (CommunicationDeliveryStatus.Failed or CommunicationDeliveryStatus.Bounced or CommunicationDeliveryStatus.Skipped) &&
		attempt.ErrorCode != "SMTP_SEND_UNCONFIRMED" && attempt.ErrorCode != "ANNOUNCEMENT_DUPLICATE_DESTINATION" &&
		attempt.RecipientSnapshotId.HasValue;

	public async Task<AnnouncementDeliveryListResult> GetAnnouncementDeliveriesAsync(Guid id, AnnouncementDeliveryListRequest input)
	{
		using var snapshot = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions
		{
			IsTransactional = true,
			IsolationLevel = IsolationLevel.Serializable
		}, requiresNew: true);
		var campaign = await RequireAnnouncementDeliveryAccessAsync(id, input.AcademicYearId, retry: false);
		var canRetry = IsManualAnnouncement(campaign) && campaign.PublishedAt.HasValue &&
			campaign.Status != CommunicationCampaignStatus.Cancelled &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.Send);
		var attempts = (await _deliveryAttemptRepository.GetQueryableAsync()).Where(row => row.CampaignId == id && row.TenantId == CurrentTenant.Id);
		attempts = input.Status switch
		{
			"Sending" => attempts.Where(row => row.Status == CommunicationDeliveryStatus.Queued),
			"Sent" => attempts.Where(row => row.Status == CommunicationDeliveryStatus.Sent || row.Status == CommunicationDeliveryStatus.Delivered ||
				row.Status == CommunicationDeliveryStatus.Read || row.Status == CommunicationDeliveryStatus.Replied || row.Status == CommunicationDeliveryStatus.Acknowledged),
			"Failed" => attempts.Where(row => row.Status == CommunicationDeliveryStatus.Failed || row.Status == CommunicationDeliveryStatus.Bounced ||
				row.Status == CommunicationDeliveryStatus.Skipped || row.Status == CommunicationDeliveryStatus.UnknownAcceptance),
			_ => throw new UserFriendlyException("Select a valid delivery status.")
		};
		var retryableCount = canRetry && input.Status == "Failed" ? await AsyncExecuter.CountAsync(attempts.Where(attempt =>
			attempt.Status != CommunicationDeliveryStatus.UnknownAcceptance && attempt.ErrorCode != "SMTP_SEND_UNCONFIRMED" &&
			attempt.ErrorCode != "ANNOUNCEMENT_DUPLICATE_DESTINATION" && attempt.RecipientSnapshotId.HasValue)) : 0;
		var recipients = (await _recipientSnapshotRepository.GetQueryableAsync()).Where(row => row.CampaignId == id && row.TenantId == CurrentTenant.Id);
		var query = from attempt in attempts
			join recipient in recipients on attempt.RecipientSnapshotId equals (Guid?)recipient.Id into recipientJoin
			from recipient in recipientJoin.DefaultIfEmpty()
			select new { Attempt = attempt, Recipient = recipient };
		var search = input.Search?.Trim().ToUpperInvariant();
		if (!string.IsNullOrEmpty(search))
			query = query.Where(row => row.Recipient != null &&
				(row.Recipient.DisplayName.ToUpper().Contains(search) || row.Recipient.RecipientType.ToUpper().Contains(search)));
		var total = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(query.OrderBy(row => row.Recipient == null ? "" : row.Recipient.DisplayName)
			.ThenBy(row => row.Attempt.Channel).ThenBy(row => row.Attempt.Id)
			.Skip(input.SkipCount).Take(Math.Clamp(input.MaxResultCount, 1, 100)));
		var studentIds = rows.Where(row => row.Recipient?.RecipientType is "Student" or "ParentGuardian" &&
			row.Recipient.RecipientId.HasValue && (row.Recipient.GetProperty<string>("AnnouncementClass") == null ||
			row.Recipient.GetProperty<string>("AnnouncementGrNumber") == null))
			.Select(row => row.Recipient!.RecipientId!.Value).Distinct().ToArray();
		var studentRepository = LazyServiceProvider.LazyGetRequiredService<IStudentRepository>();
		var studentQuery = CommunicationAcademicAudience.InYear(await studentRepository.GetQueryableWithoutAutoIncludesAsync(),
			input.AcademicYearId, (await RequireCampaignAcademicYearAsync(input.AcademicYearId))!);
		var placements = await AsyncExecuter.ToListAsync(studentQuery.Where(student => Enumerable.Contains(studentIds, student.Id))
			.Select(student => new { student.Id, Class = student.Standard == null ? null : student.Standard.Name,
				Division = student.Division == null ? null : student.Division.Name, student.GrNumber, student.GrNo }));
		var byStudent = placements.ToDictionary(row => row.Id);
		var items = rows.Select(row => new AnnouncementDeliveryRowDto
		{
			Id = row.Attempt.Id, RecipientName = row.Recipient == null ? "Unavailable recipient" : RecipientPresentation.For(row.Recipient).Name,
			StudentName = row.Recipient == null ? null : RecipientPresentation.For(row.Recipient).StudentName,
			RecipientType = row.Recipient?.RecipientType ?? "Unknown",
			GrNumber = row.Recipient?.GetProperty<string>("AnnouncementGrNumber") ?? byStudent.GetValueOrDefault(row.Recipient?.RecipientId ?? Guid.Empty)?.GrNumber ??
				byStudent.GetValueOrDefault(row.Recipient?.RecipientId ?? Guid.Empty)?.GrNo?.ToString(System.Globalization.CultureInfo.InvariantCulture),
			ClassName = row.Recipient?.GetProperty<string>("AnnouncementClass") ?? byStudent.GetValueOrDefault(row.Recipient?.RecipientId ?? Guid.Empty)?.Class,
			DivisionName = row.Recipient?.GetProperty<string>("AnnouncementDivision") ?? byStudent.GetValueOrDefault(row.Recipient?.RecipientId ?? Guid.Empty)?.Division,
			Channel = row.Attempt.Channel, Status = row.Attempt.Status,
			SentAt = row.Attempt.SentAt ?? row.Attempt.DeliveredAt,
			FailureReason = row.Attempt.ErrorMessage ?? row.Attempt.ErrorCode,
			CanRetry = canRetry && CanRetryAnnouncementAttempt(row.Attempt), AttemptNumber = row.Attempt.AttemptNumber
		}).ToList();
		await snapshot.CompleteAsync();
		return new AnnouncementDeliveryListResult(total, items, retryableCount);
	}

	private sealed record AnnouncementRetryHistory(int AttemptNumber, string? ErrorCode, string? ErrorMessage,
		CommunicationDeliveryStatus Status, DateTimeOffset RetriedAt, Guid? RetriedBy);

	private static void RecordAnnouncementRetryHistory(DeliveryAttempt attempt, DateTimeOffset now, Guid? retriedBy)
	{
		var history = Deserialize(attempt.GetProperty<string>("AnnouncementRetryHistory"), new List<AnnouncementRetryHistory>());
		history.Add(new AnnouncementRetryHistory(attempt.AttemptNumber, attempt.ErrorCode, attempt.ErrorMessage,
			attempt.Status, now, retriedBy));
		attempt.SetProperty("AnnouncementRetryHistory", Serialize(history));
	}

	public async Task<int> RetryAnnouncementDeliveriesAsync(Guid id, Guid academicYearId, AnnouncementRetryRequest input)
	{
		await LockAnnouncementPublicationAsync(id);
		var campaign = await RequireAnnouncementDeliveryAccessAsync(id, academicYearId, retry: true);
		if (!IsManualAnnouncement(campaign) || !campaign.PublishedAt.HasValue || campaign.Status == CommunicationCampaignStatus.Cancelled)
			throw new UserFriendlyException("This announcement cannot be retried.");
		var query = (await _deliveryAttemptRepository.GetQueryableAsync()).Where(row => row.CampaignId == id && row.TenantId == CurrentTenant.Id);
		var attempts = await AsyncExecuter.ToListAsync(query);
		var selected = attempts.Where(row => (!input.AttemptId.HasValue || row.Id == input.AttemptId) && CanRetryAnnouncementAttempt(row)).ToList();
		if (selected.Count == 0) return 0;
		var audience = Deserialize(campaign.AudienceDefinitionJson, new CommunicationAudienceDefinitionDto());
		var formats = ReadAnnouncementFormats(campaign.AudienceDefinitionJson);
		var resolution = await ResolveAcademicAudienceAsync(id, audience, campaign.AcademicYearId,
			selected.Any(row => row.Channel == CommunicationChannelType.Email), includeAnnouncementFields: true);
		if (resolution.BlockingIssues.Count > 0)
			throw new UserFriendlyException("The original announcement audience is currently unavailable.");
		var snapshots = await AsyncExecuter.ToListAsync((await _recipientSnapshotRepository.GetQueryableAsync())
			.Where(row => row.CampaignId == id && row.TenantId == CurrentTenant.Id));
		var original = snapshots.ToDictionary(row => row.Id);
		var candidates = resolution.Recipients.ToLookup(row => (row.RecipientType, Identity: row.RecipientId ?? row.UserId));
		var inboxAccounts = await AnnouncementInbox.ResolveAsync(resolution.Recipients);
		var providers = await GetAnnouncementProvidersAsync(selected.Select(row => row.Channel)
			.Where(channel => channel != CommunicationChannelType.InApp).Distinct().ToList());
		await ValidateTemplateApprovalAsync(campaign, providers.Values);
		var configured = await ReadNotificationChannelsAsync();
		var queuedEmails = new List<AnnouncementEmailDeliveryReference>();
		var processed = 0;
		foreach (var attempt in selected)
		{
			if (!original.TryGetValue(attempt.RecipientSnapshotId!.Value, out var snapshot)) continue;
			var identity = snapshot.RecipientId ?? snapshot.UserId;
			if (!identity.HasValue) continue;
			var matching = candidates[(snapshot.RecipientType, identity)]
				.Where(row => row.IsEligible && (snapshot.RecipientType != "ParentGuardian" ||
					row.DisplayName == snapshot.DisplayName)).ToList();
			if (matching.Count != 1 || !configured.Contains(attempt.Channel)) continue;
			var recipient = matching[0];
			var inbox = attempt.Channel == CommunicationChannelType.InApp;
			var account = inbox ? inboxAccounts.GetValueOrDefault(recipient.Id) : null;
			var provider = providers.GetValueOrDefault(attempt.Channel);
			if (inbox ? account == null : provider == null) continue;
			var destination = inbox ? account!.UserId?.ToString() ?? "" : ResolveAnnouncementDestination(recipient, attempt.Channel);
			if (string.IsNullOrWhiteSpace(destination) ||
				provider?.ConsentRequired == true && !await HasOptedInConsentAsync(recipient, attempt.Channel, destination)) continue;
			if (attempts.Any(other => other.Id != attempt.Id && other.Channel == attempt.Channel &&
				string.Equals(other.Destination, destination, StringComparison.OrdinalIgnoreCase) &&
				(!CommunicationCampaignDeliveryStatusResolver.IsFailed(other.Status) || other.Status == CommunicationDeliveryStatus.UnknownAcceptance))) continue;
			var documents = attempt.Channel == CommunicationChannelType.Email
				? Deserialize(campaign.AttachmentsJson, new List<CommunicationAttachmentDto>()) : [];
			var includeDocuments = documents.Count > 0;
			var documentLinks = AnnouncementDocumentLinks(documents);
			var rendered = formats == null && !inbox && attempt.Channel != CommunicationChannelType.Email ? null : AnnouncementFormatRenderer.Render(attempt.Channel,
				formats?.Find(format => format.Channel == attempt.Channel),
				new AnnouncementFormatValues(campaign.Title, AnnouncementFormatRenderer.PlainMessage(campaign.Body),
					NormalizeAnnouncementLink(campaign.LinkUrl), campaign.ScheduledAt, campaign.DueAt, recipient.DisplayName,
					AnnouncementSchoolTimeZone, recipient.RecipientType, recipient.RecipientId,
					resolution.AnnouncementFields.GetValueOrDefault(recipient.Id), includeDocuments, documentLinks,
					RecipientPresentation.For(recipient)), preview: false, requireContent: true);
			if (rendered?.Errors.Count > 0) continue;
			var gateway = inbox ? null : GetGateway(attempt.Channel, provider!.ProviderName);
			if (gateway is QueueOnlyCommunicationChannelGateway) continue;
			RecordAnnouncementRetryHistory(attempt, DateTimeOffset.UtcNow, CurrentUser.Id);
			attempt.AttemptNumber++;
			attempt.Destination = destination;
			attempt.ProviderName = provider?.ProviderName ?? AnnouncementInboxDelivery.ProviderName;
			attempt.ErrorCode = null;
			attempt.ErrorMessage = null;
			attempt.ProviderMessageId = null;
			attempt.QueuedAt = DateTimeOffset.UtcNow;
			attempt.SentAt = null;
			attempt.DeliveredAt = null;
			attempt.ReadAt = null;
			var request = new CommunicationSendRequest
			{
				CampaignId = id, RecipientSnapshotId = snapshot.Id, Channel = attempt.Channel,
				ProviderName = attempt.ProviderName, Destination = destination,
				Subject = (formats == null && attempt.Channel == CommunicationChannelType.Email ? campaign.Subject : rendered?.Subject)
					?? campaign.Subject ?? campaign.Title,
				Body = rendered?.Body ?? AnnouncementFormatRenderer.AppendDocumentLinks(campaign.Body, documentLinks), LinkUrl = rendered == null ? campaign.LinkUrl : null,
				HtmlBody = attempt.Channel == CommunicationChannelType.Email && rendered != null
					? AnnouncementFormatRenderer.EmailHtml(formats == null && NormalizeAnnouncementLink(campaign.LinkUrl) is { } link
						? rendered.Body + "\n\n" + link : rendered.Body, documentLinks) : null,
				LanguageCode = recipient.PreferredLanguageCode, AttemptNumber = attempt.AttemptNumber
			};
			var result = inbox ? await AnnouncementInbox.SendAsync(campaign, account!, rendered!) :
				attempt.Channel == CommunicationChannelType.Email
					? AddQueuedAnnouncementEmail(queuedEmails, campaign, attempt, request, includeDocuments)
					: await gateway!.SendAsync(request);
			attempt.Status = result.Status;
			attempt.ErrorCode = result.ErrorCode;
			attempt.ErrorMessage = result.ErrorMessage;
			attempt.ProviderMessageId = result.ProviderMessageId;
			attempt.SentAt = result.SentAt;
			if (inbox) attempt.DeliveredAt = result.SentAt;
			attempt.EstimatedCost = result.EstimatedCost;
			await _deliveryAttemptRepository.UpdateAsync(attempt);
			processed++;
		}
		if (processed == 0)
			throw new UserFriendlyException("No failed deliveries are currently eligible for retry. Review recipient and channel availability.");
		await CurrentUnitOfWork!.SaveChangesAsync();
		await RefreshAnnouncementEmailOutcomeAsync(campaign);
		await EnqueueAnnouncementEmailBatchesAsync(queuedEmails);
		return processed;
	}
}
