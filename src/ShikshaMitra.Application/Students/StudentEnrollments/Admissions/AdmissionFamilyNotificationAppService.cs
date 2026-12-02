using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal sealed record AdmissionFamilyMessage(AdmissionApplication Application, Guid AcademicYearId, Guid AcademicMediumId, string Revision,
	AdmissionParentRecipientDto Recipient, string RecipientFingerprint, string Subject, string Body, string? PrivateLink = null);

[Authorize, RemoteService(false), DisableAuditing]
public class AdmissionFamilyNotificationAppService(AdmissionParentRegistrationAccess access, AdmissionParentRegistrationData data,
	AdmissionFamilyDocumentReminderSource reminders, CommunicationAppService communication, INotificationPersonalWriteLock writeLock)
	: ApplicationService, IAdmissionFamilyNotificationAppService
{
	internal const string DecisionSource = "AdmissionFamilyDecision";
	internal const string ReminderSource = "AdmissionFamilyDocumentReminder";

	public virtual async Task<AdmissionFamilyNotificationContextDto> GetAsync(Guid applicationId)
	{
		var application = await access.StaffAsync(applicationId, false);
		var canEdit = await AuthorizationService.IsGrantedAsync(Permissions.Students.AdmissionApplications.Edit);
		var canPrepare = canEdit && await AuthorizationService.IsGrantedAsync(Permissions.Communication.Campaigns.Add);
		var canApprove = canEdit && await AuthorizationService.IsGrantedAsync(Permissions.Communication.Campaigns.Approve);
		var canPublish = canEdit && await AuthorizationService.IsGrantedAsync(Permissions.Communication.Campaigns.Send);
		if (!canPrepare && !canApprove && !canPublish)
			return new(application.ConcurrencyStamp, false, false, null, null, false, false, null, null);
		var decision = await ReadAsync(application, DecisionSource);
		var reminder = await ReadAsync(application, ReminderSource);
		return new(application.ConcurrencyStamp, canPrepare && decision != null, canPrepare && reminder != null,
			decision?.Recipient.FullName, reminder?.Recipient.FullName, canApprove, canPublish,
			decision == null ? null : await communication.FindAdmissionFamilyCampaignAsync(DecisionSource, decision),
			reminder == null ? null : await communication.FindAdmissionFamilyCampaignAsync(ReminderSource, reminder));
	}

	[UnitOfWork(true)]
	public virtual Task<AdmissionFamilyNotificationResultDto> PrepareDecisionAsync(Guid applicationId, PrepareAdmissionFamilyNotificationDto input) =>
		PrepareAsync(applicationId, input, DecisionSource);

	[UnitOfWork(true)]
	public virtual Task<AdmissionFamilyNotificationResultDto> PrepareDocumentReminderAsync(Guid applicationId, PrepareAdmissionFamilyNotificationDto input) =>
		PrepareAsync(applicationId, input, ReminderSource);

	private async Task<AdmissionFamilyNotificationResultDto> PrepareAsync(Guid applicationId, PrepareAdmissionFamilyNotificationDto input, string source)
	{
		await AuthorizationService.CheckAsync(Permissions.Communication.Campaigns.Add);
		if (string.IsNullOrWhiteSpace(input.IdempotencyKey) || input.IdempotencyKey.Length > 128)
			throw AdmissionParentRegistrationData.Invalid("A valid retry key is required.");
		await writeLock.AcquireAsync([$"admission-family:{applicationId:N}:{source}"], default);
		var application = await access.StaffAsync(applicationId, true);
		var message = await ReadAsync(application, source) ?? throw Unavailable();
		var existing = await communication.FindAdmissionFamilyCampaignAsync(source, message, input.IdempotencyKey, input.RetryCampaignId);
		if (existing != null) return existing;
		if (input.ConcurrencyStamp != application.ConcurrencyStamp) throw AdmissionParentRegistrationData.Conflict();
		return await communication.PrepareAdmissionFamilyCampaignAsync(source, message, input.IdempotencyKey, input.RetryCampaignId);
	}

	internal async Task<AdmissionFamilyMessage?> ReadAsync(AdmissionApplication application, string source, bool includeLink = false)
	{
		var decision = source == DecisionSource ? AdmissionFamilyDecisionNotice.From(application.Status, application.DecisionAt) : null;
		var reminder = source == ReminderSource && await AuthorizationService.IsGrantedAsync(Permissions.Students.AdmissionDocuments.Upload)
			? await reminders.ReadAsync(application, includeLink) : null;
		if (decision == null && reminder == null) return null;
		var applicant = await data.Repo<AdmissionApplicant>().GetAsync(application.ApplicantId);
		var recipient = reminder?.Recipient ?? AdmissionParentRegistrationData.Recipients(applicant).SingleOrDefault(item => item.IsMainContact && item.CanSend);
		if (recipient == null) return null;
		var cycle = await data.Repo<AdmissionCycle>().GetAsync(application.AdmissionCycleId);
		var offering = await data.Repo<AdmissionOffering>().GetAsync(application.AdmissionOfferingId);
		var revision = decision?.Revision ?? reminder!.RegistrationId.ToString("N");
		return new(application, cycle.AcademicYearId, offering.MediumId, revision, recipient, AdmissionParentRegistrationData.RecipientFingerprint(applicant, recipient),
			decision != null ? "Your admission decision" : "Outstanding admission documents",
			decision?.Body ?? "Your school is still waiting for admission documents. Use your secure school registration link to upload them.", reminder?.PrivateLink);
	}

	internal static BusinessException Unavailable() => new("AdmissionFamilyNotification:Unavailable", "This family message is no longer available. Refresh the application and check the saved contact or documents.");
}
