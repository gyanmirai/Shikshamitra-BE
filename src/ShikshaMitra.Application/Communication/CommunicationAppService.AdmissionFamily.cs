using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using static ShikshaMitra.Students.StudentEnrollments.Admissions.AdmissionFamilyNotificationAppService;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private const string FamilyRevision = "AdmissionFamilyRevision";
	private const string FamilyRecipient = "AdmissionFamilyRecipientFingerprint";
	private const string FamilyRequestKey = "AdmissionFamilyRequestKey";
	private const string FamilyRetryCampaign = "AdmissionFamilyRetryCampaignId";

	private static bool IsAdmissionFamilyCampaign(string? source) => source is DecisionSource or ReminderSource;

	internal async Task<AdmissionFamilyNotificationResultDto?> FindAdmissionFamilyCampaignAsync(string source, AdmissionFamilyMessage message,
		string? requestKey = null, Guid? retryCampaignId = null)
	{
		var campaigns = await _campaignRepository.GetListAsync(item => item.TenantId == CurrentTenant.Id && !item.IsDeleted &&
			item.SourceModule == CommunicationSourceModule.Student && item.SourceEntityType == source && item.SourceEntityId == message.Application.Id);
		var replay = requestKey == null ? null : campaigns.FirstOrDefault(item => item.GetProperty<string>(FamilyRequestKey) == requestKey);
		if (replay != null && (!MatchesFamilyMessage(replay, message) ||
			replay.GetProperty<string>(FamilyRetryCampaign) != retryCampaignId?.ToString("N")))
			throw AdmissionParentRegistrationData.Conflict();
		var existing = replay ?? campaigns.OrderByDescending(item => item.CreationTime)
			.FirstOrDefault(item => (item.Status != CommunicationCampaignStatus.Cancelled || item.PublishedAt.HasValue) && MatchesFamilyMessage(item, message));
		if (retryCampaignId.HasValue && replay == null)
		{
			if (existing?.Id != retryCampaignId || !await CanRetryAdmissionFamilyCampaignAsync(existing)) throw Unavailable();
			return null;
		}
		return existing == null ? null : await DescribeAdmissionFamilyCampaignAsync(existing);
	}

	internal async Task<AdmissionFamilyNotificationResultDto> PrepareAdmissionFamilyCampaignAsync(string source, AdmissionFamilyMessage message,
		string requestKey, Guid? retryCampaignId)
	{
		var created = await CreateCampaignCoreAsync(new CreateUpdateCommunicationCampaignDto
		{
			AcademicYearId = message.AcademicYearId, AcademicMediumId = message.AcademicMediumId,
			SourceModule = CommunicationSourceModule.Student, SourceEntityType = source,
			SourceEntityId = message.Application.Id, SourceReference = message.Application.ApplicationNumber, CampaignType = "Notification",
			Title = message.Subject + " - " + message.Application.ApplicationNumber,
			Subject = message.Subject + " - " + message.Application.ApplicationNumber, Body = message.Body,
			Channels = [CommunicationChannelType.Email], FallbackOrder = [CommunicationChannelType.Email],
			AudienceDefinition = new CommunicationAudienceDefinitionDto { ExplicitRecipients = [new()
			{
				RecipientType = "AdmissionInquiry", RecipientId = message.Application.ApplicantId,
				DisplayName = message.Recipient.FullName, Email = message.Recipient.Email, IsParentDefault = true
			}] }
		});
		var campaign = await _campaignRepository.GetAsync(created.Id);
		campaign.SetProperty(FamilyRevision, message.Revision);
		campaign.SetProperty(FamilyRecipient, message.RecipientFingerprint);
		campaign.SetProperty(FamilyRequestKey, requestKey);
		if (retryCampaignId.HasValue) campaign.SetProperty(FamilyRetryCampaign, retryCampaignId.Value.ToString("N"));
		await _campaignRepository.UpdateAsync(campaign, autoSave: true);
		return await DescribeAdmissionFamilyCampaignAsync(campaign);
	}

	private async Task<CommunicationCampaignDto> SubmitAdmissionFamilyCampaignForApprovalAsync(Guid id)
	{
		using var work = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		await LazyServiceProvider.LazyGetRequiredService<INotificationPersonalWriteLock>().AcquireAsync([$"admission-family-publish:{id:N}"], default);
		var campaign = await _campaignRepository.GetAsync(id);
		var application = await RequireFamilyApplicationAsync(campaign, write: true) ?? throw Unavailable();
		if (campaign.Status is not (CommunicationCampaignStatus.Draft or CommunicationCampaignStatus.PendingApproval) ||
			campaign.PublishedAt.HasValue || await HasCampaignHistoryAsync(id)) throw Unavailable();
		await ReadCurrentFamilyMessageAsync(campaign, application, includeLink: false);
		campaign.ApprovalRequired = true;
		campaign.Status = CommunicationCampaignStatus.PendingApproval;
		campaign.RejectionReason = null;
		await _campaignRepository.UpdateAsync(campaign, autoSave: true);
		await work.CompleteAsync();
		return MapCampaign(campaign);
	}

	private async Task<CommunicationCampaignDto> PublishAdmissionFamilyCampaignAsync(Guid id)
	{
		using var work = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		await LazyServiceProvider.LazyGetRequiredService<INotificationPersonalWriteLock>().AcquireAsync([$"admission-family-publish:{id:N}"], default);
		var campaign = await _campaignRepository.GetAsync(id);
		var application = await RequireFamilyApplicationAsync(campaign, write: true) ?? throw Unavailable();
		if (campaign.Status is not (CommunicationCampaignStatus.Draft or CommunicationCampaignStatus.PendingApproval or CommunicationCampaignStatus.Approved) ||
			campaign.PublishedAt.HasValue || await HasCampaignHistoryAsync(id)) throw Unavailable();
		var message = await ReadCurrentFamilyMessageAsync(campaign, application, includeLink: true);
		ValidateParentRegistrationAudience(Deserialize(campaign.AudienceDefinitionJson, new CommunicationAudienceDefinitionDto()),
			Deserialize(campaign.ChannelsJson, new List<CommunicationChannelType>()), application.ApplicantId, message.Recipient);
		var result = await PublishCampaignCoreAsync(campaign, message.PrivateLink, application.InquiryId);
		await work.CompleteAsync();
		return result;
	}

	private async Task<AdmissionFamilyMessage> ReadCurrentFamilyMessageAsync(CommunicationCampaign campaign, AdmissionApplication application, bool includeLink)
	{
		var message = await LazyServiceProvider.LazyGetRequiredService<AdmissionFamilyNotificationAppService>()
			.ReadAsync(application, campaign.SourceEntityType!, includeLink);
		return message != null && MatchesFamilyMessage(campaign, message) ? message : throw Unavailable();
	}

	private async Task<AdmissionApplication?> RequireFamilyApplicationAsync(CommunicationCampaign campaign, bool write = false)
	{
		if (!IsAdmissionFamilyCampaign(campaign.SourceEntityType)) return null;
		if (campaign.TenantId != CurrentTenant.Id || campaign.SourceModule != CommunicationSourceModule.Student || campaign.SourceEntityId is not Guid applicationId)
			throw new EntityNotFoundException(typeof(CommunicationCampaign), campaign.Id);
		var application = await LazyServiceProvider.LazyGetRequiredService<AdmissionParentRegistrationAccess>().StaffAsync(applicationId, write);
		if (write && campaign.SourceEntityType == DecisionSource)
			throw new BusinessException("Communication:IntegrationCampaignReadOnly");
		return application;
	}

	private async Task<IQueryable<CommunicationCampaign>> ApplyFamilyCampaignScopeAsync(IQueryable<CommunicationCampaign> query)
	{
		if (!CurrentTenant.Id.HasValue || !await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View))
			return query.Where(item => item.SourceEntityType != DecisionSource && item.SourceEntityType != ReminderSource);
		var applications = await LazyServiceProvider.LazyGetRequiredService<AdmissionApplicationScopeAccessService>().GetScopedApplicationsAsync();
		return query.Where(item => item.SourceEntityType != DecisionSource && item.SourceEntityType != ReminderSource ||
			item.SourceModule == CommunicationSourceModule.Student && applications.Any(application => !application.IsDeleted && application.Id == item.SourceEntityId));
	}

	private static bool MatchesFamilyMessage(CommunicationCampaign campaign, AdmissionFamilyMessage message) =>
		campaign.GetProperty<string>(FamilyRevision) == message.Revision && campaign.GetProperty<string>(FamilyRecipient) == message.RecipientFingerprint;

	private async Task<AdmissionFamilyNotificationResultDto> DescribeAdmissionFamilyCampaignAsync(CommunicationCampaign campaign) =>
		new(campaign.Id, campaign.Status.ToString(), campaign.Subject, campaign.Body)
		{
			RequiresApproval = campaign.ApprovalRequired || campaign.Status == CommunicationCampaignStatus.Draft &&
				await RequiresApprovalAsync(campaign, campaign.EligibleRecipientCount),
			CanRetry = await CanRetryAdmissionFamilyCampaignAsync(campaign)
		};

	private async Task<bool> CanRetryAdmissionFamilyCampaignAsync(CommunicationCampaign? campaign)
	{
		if (campaign == null || campaign.Status != CommunicationCampaignStatus.Failed || !campaign.PublishedAt.HasValue) return false;
		var attempts = await _deliveryAttemptRepository.GetListAsync(row => row.CampaignId == campaign.Id && row.TenantId == CurrentTenant.Id);
		return attempts.Count == 1 && attempts[0].Channel == CommunicationChannelType.Email &&
			attempts[0].Status == CommunicationDeliveryStatus.Failed && ParentRegistrationAttemptCanRetry(attempts[0]);
	}

	private static void RejectFamilyCampaignEditing(string? source)
	{
		if (IsAdmissionFamilyCampaign(source?.Trim())) throw new BusinessException("Communication:IntegrationCampaignReadOnly");
	}
}
