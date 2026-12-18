using System;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	public async Task RemoveAnnouncementAsync(Guid id, string reason, Guid? academicYearId = null)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.Delete);
		await LockAnnouncementPublicationAsync(id);
		var campaign = await _campaignRepository.GetAsync(id);
		if (!IsManualAnnouncement(campaign))
			throw new EntityNotFoundException(typeof(CommunicationCampaign), id);
		await RequireSelectedCampaignAcademicYearAsync(campaign, academicYearId);
		await _notificationCompatibility.EnsureGenericWorkflowAsync(campaign.CampaignType, campaign.TemplateId);
		await RequireFamilyApplicationAsync(campaign, write: true);

		if (campaign.Status == CommunicationCampaignStatus.Cancelled) return;
		var removalReason = reason?.Trim();
		if (string.IsNullOrEmpty(removalReason) || removalReason.Length > 500)
			throw new UserFriendlyException("Enter a removal reason of 1 to 500 characters.");

		campaign.Status = CommunicationCampaignStatus.Cancelled;
		campaign.SetProperty("AnnouncementRemovalReason", removalReason);
		await _campaignRepository.UpdateAsync(campaign, autoSave: true);
	}

	public Task<CommunicationCampaignDto> ScheduleAnnouncementAsync(Guid id, Guid? academicYearId = null)
		=> RunAnnouncementPublicationAsync(id, academicYearId, publishNow: false);

	public Task<CommunicationCampaignDto> PublishAnnouncementNowAsync(Guid id, Guid? academicYearId = null)
		=> RunAnnouncementPublicationAsync(id, academicYearId, publishNow: true);

	private async Task LockAnnouncementPublicationAsync(Guid id)
	{
		if (CurrentTenant.Id is Guid tenantId)
			await SettingsLock.AcquireAsync(tenantId, $"announcement-publish:{id:N}");
	}

	private static bool IsManualAnnouncement(CommunicationCampaign campaign) =>
		IsAnnouncementCampaign(campaign.CampaignType) && campaign.SourceModule == CommunicationSourceModule.Manual;

	private async Task<CommunicationCampaignDto> RunAnnouncementPublicationAsync(Guid id, Guid? academicYearId, bool publishNow)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.Send);
		await LockAnnouncementPublicationAsync(id);
		var campaign = await _campaignRepository.GetAsync(id);
		if (!IsManualAnnouncement(campaign))
			throw new EntityNotFoundException(typeof(CommunicationCampaign), id);
		await RequireSelectedCampaignAcademicYearAsync(campaign, academicYearId);

		if (publishNow)
			campaign.ScheduledAt = DateTimeOffset.UtcNow;

		return await PublishCampaignCoreAsync(campaign, scheduleFuture: !publishNow);
	}

	private async Task<CommunicationCampaignDto> QueueAnnouncementAsync(CommunicationCampaign campaign, DateTimeOffset publishAt)
	{
		if (campaign.Status != CommunicationCampaignStatus.Scheduled)
		{
			if (campaign.TenantId is not Guid tenantId || CurrentUser.Id is not Guid userId)
				throw new AbpAuthorizationException();

			campaign.Status = CommunicationCampaignStatus.Scheduled;
			await _campaignRepository.UpdateAsync(campaign, autoSave: true);
			var jobs = LazyServiceProvider.LazyGetRequiredService<IBackgroundJobManager>();
			var delay = publishAt - DateTimeOffset.UtcNow;
			await jobs.EnqueueAsync(new AnnouncementDeliveryArgs(tenantId, campaign.Id, userId, publishAt),
				delay: delay > TimeSpan.Zero ? delay : null);
		}

		return await MapCampaignWithSettingsAsync(campaign);
	}

	internal async Task DispatchScheduledAnnouncementAsync(AnnouncementDeliveryArgs args)
	{
		await LockAnnouncementPublicationAsync(args.AnnouncementId);
		var campaign = await _campaignRepository.FindAsync(args.AnnouncementId);
		if (campaign == null || !IsManualAnnouncement(campaign) || campaign.TenantId != args.TenantId ||
			campaign.Status != CommunicationCampaignStatus.Scheduled || campaign.PublishedAt.HasValue ||
			campaign.ScheduledAt != args.PublishAt)
			return;

		var canDeliver = campaign.DueAt > DateTimeOffset.UtcNow && CurrentUser.Id == args.UserId;
		if (canDeliver)
		{
			try
			{
				await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.Send);
				await RequireSelectedCampaignAcademicYearAsync(campaign, campaign.AcademicYearId);
			}
			catch (AbpAuthorizationException)
			{
				canDeliver = false;
			}
		}

		if (canDeliver)
		{
			await PublishCampaignCoreAsync(campaign);
			return;
		}

		campaign.Status = CommunicationCampaignStatus.Failed;
		await _campaignRepository.UpdateAsync(campaign, autoSave: true);
	}
}
