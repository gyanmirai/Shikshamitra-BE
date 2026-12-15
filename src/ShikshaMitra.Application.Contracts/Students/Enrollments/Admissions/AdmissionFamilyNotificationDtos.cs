using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public sealed record AdmissionFamilyNotificationResultDto(Guid CampaignId, string Status, string? Subject, string Body)
{
	public bool RequiresApproval { get; init; }
	public bool CanRetry { get; init; }
}

public sealed record AdmissionFamilyNotificationContextDto(string ConcurrencyStamp, bool CanPrepareDecision,
	bool CanPrepareDocumentReminder, string? DecisionRecipient, string? DocumentReminderRecipient, bool CanApprove, bool CanPublish,
	AdmissionFamilyNotificationResultDto? DecisionCampaign, AdmissionFamilyNotificationResultDto? DocumentReminderCampaign);

public sealed class PrepareAdmissionFamilyNotificationDto
{
	[Required, StringLength(128)] public string ConcurrencyStamp { get; init; } = string.Empty;
	[Required, StringLength(128)] public string IdempotencyKey { get; init; } = string.Empty;
	public Guid? RetryCampaignId { get; init; }
}

public interface IAdmissionFamilyNotificationAppService : IApplicationService
{
	Task<AdmissionFamilyNotificationContextDto> GetAsync(Guid applicationId);
	Task<AdmissionFamilyNotificationResultDto> PrepareDecisionAsync(Guid applicationId, PrepareAdmissionFamilyNotificationDto input);
	Task<AdmissionFamilyNotificationResultDto> PrepareDocumentReminderAsync(Guid applicationId, PrepareAdmissionFamilyNotificationDto input);
}
