using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private const string InquiryAcknowledgementSource = "AdmissionInquiryAcknowledgement";
	private const int MaxAcknowledgementAttempts = 3;

	internal async Task<CommunicationCampaignDto> PrepareInquiryAcknowledgementAsync(AdmissionInquiry inquiry, AdmissionCycle cycle, string recipientEmail)
	{
		var existing = await _campaignRepository.FirstOrDefaultAsync(item =>
			item.SourceEntityType == InquiryAcknowledgementSource && item.SourceEntityId == inquiry.Id);
		if (existing != null) return MapCampaign(existing);
		var school = inquiry.TenantId.HasValue
			? await LazyServiceProvider.LazyGetRequiredService<ITenantRepository>().FindAsync(inquiry.TenantId.Value)
			: null;
		var schoolName = school == null ? "our school" : InstituteBranding.Read(school).SchoolName;
		return await CreateCampaignCoreAsync(new CreateUpdateCommunicationCampaignDto
		{
			AcademicYearId = cycle.AcademicYearId,
			SourceModule = CommunicationSourceModule.Student,
			SourceEntityType = InquiryAcknowledgementSource, SourceEntityId = inquiry.Id,
			SourceReference = inquiry.InquiryNumber, CampaignType = "Notification",
			Title = "Admission inquiry received: " + inquiry.InquiryNumber,
			Subject = "Admission Inquiry Received - " + inquiry.InquiryNumber,
			Body = $"Dear Parent,\n\nThank you for your admission inquiry for {inquiry.ApplicantName} at {schoolName}.\n\n" +
				$"Your inquiry number is {inquiry.InquiryNumber}.\n\nOur admissions team will contact you shortly.\n\n" +
				$"Regards,\nAdmissions Team\n{schoolName}",
			Channels = [CommunicationChannelType.Email], FallbackOrder = [CommunicationChannelType.Email],
			LanguageCode = "en",
			AudienceDefinition = new CommunicationAudienceDefinitionDto
			{
				ExplicitRecipients = [new()
				{
					RecipientType = "AdmissionInquiry", RecipientId = inquiry.ApplicantId ?? inquiry.Id,
					DisplayName = inquiry.ApplicantName, Email = recipientEmail, PreferredLanguageCode = "en", IsParentDefault = true
				}]
			}
		});
	}

	internal async Task<(CommunicationCampaignDto Campaign, bool Retryable)> PublishInquiryAcknowledgementAsync(Guid campaignId, AdmissionInquiry inquiry)
	{
		await LockAnnouncementPublicationAsync(campaignId);
		var campaign = await _campaignRepository.GetAsync(campaignId);
		if (campaign.SourceEntityType != InquiryAcknowledgementSource || campaign.SourceEntityId != inquiry.Id ||
			campaign.TenantId != inquiry.TenantId)
			throw new InvalidOperationException("The notification does not belong to this inquiry.");
		var audience = Deserialize(campaign.AudienceDefinitionJson, new CommunicationAudienceDefinitionDto());
		var recipient = audience.ExplicitRecipients.Single();
		if (recipient.RecipientId != (inquiry.ApplicantId ?? inquiry.Id) ||
			!string.Equals(recipient.Email, inquiry.Email, StringComparison.OrdinalIgnoreCase))
			throw new InvalidOperationException("The inquiry recipient changed before delivery.");
		if (campaign.Status is CommunicationCampaignStatus.PendingApproval or CommunicationCampaignStatus.Cancelled ||
			!string.IsNullOrWhiteSpace(campaign.RejectionReason))
			return (MapCampaign(campaign), false);

		var attempts = await _deliveryAttemptRepository.GetListAsync(row => row.CampaignId == campaignId);
		var previous = attempts.OrderByDescending(row => row.AttemptNumber).FirstOrDefault();
		if ((campaign.PublishedAt.HasValue || await HasCampaignHistoryAsync(campaignId)) &&
			(previous == null || !CanRetryAcknowledgement(previous) || attempts.Any(row => !IsDefiniteAcknowledgementRejection(row))))
			return (MapCampaign(campaign), false);
		CommunicationCampaignDto result;
		try
		{
			result = await PublishCampaignCoreAsync(campaign, relatedInquiryId: inquiry.Id, acknowledgementRetry: previous);
		}
		catch (BusinessException error) when (error.Code == "Communication:ApprovalRequired")
		{
			// Policy may have changed since the campaign was prepared.
			campaign.ApprovalRequired = true;
			campaign.Status = CommunicationCampaignStatus.PendingApproval;
			await _campaignRepository.UpdateAsync(campaign, autoSave: true);
			return (MapCampaign(campaign), false);
		}
		attempts = await _deliveryAttemptRepository.GetListAsync(row => row.CampaignId == campaignId);
		var latest = attempts.OrderByDescending(row => row.AttemptNumber).FirstOrDefault();
		return (result, latest != null && CanRetryAcknowledgement(latest));
	}

	private static bool IsDefiniteAcknowledgementRejection(DeliveryAttempt attempt) =>
		attempt.Channel == CommunicationChannelType.Email && attempt.Status == CommunicationDeliveryStatus.Failed &&
		attempt.ErrorCode == "SMTP_SEND_FAILED";

	private static bool CanRetryAcknowledgement(DeliveryAttempt attempt) =>
		IsDefiniteAcknowledgementRejection(attempt) && attempt.AttemptNumber < MaxAcknowledgementAttempts;

	private static void RejectInquiryAcknowledgementEditing(string? source)
	{
		if (source?.Trim() == InquiryAcknowledgementSource)
			throw new BusinessException("Communication:IntegrationCampaignReadOnly");
	}
}
