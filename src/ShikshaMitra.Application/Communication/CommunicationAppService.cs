using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using static ShikshaMitra.Students.StudentEnrollments.Admissions.AdmissionFamilyNotificationAppService;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService : ApplicationService, ICommunicationAppService
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
	{
		Converters = { new JsonStringEnumConverter() }
	};

	private readonly IRepository<CommunicationCampaign, Guid> _campaignRepository;
	private readonly IRepository<CommunicationTemplate, Guid> _templateRepository;
	private readonly IRepository<ChannelProviderSetting, Guid> _providerSettingRepository;
	private readonly IRepository<ConsentRecord, Guid> _consentRecordRepository;
	private readonly IRepository<CommunicationRecipientSnapshot, Guid> _recipientSnapshotRepository;
	private readonly IRepository<DeliveryAttempt, Guid> _deliveryAttemptRepository;
	private readonly IRepository<CommunicationReply, Guid> _replyRepository;
	private readonly IRepository<UsageLedgerEntry, Guid> _usageLedgerRepository;
	private readonly IRepository<CommunicationApprovalRule, Guid> _approvalRuleRepository;
	private readonly ICommunicationAudienceResolver _audienceResolver;
	private readonly IEnumerable<ICommunicationChannelGateway> _channelGateways;
	private readonly NotificationTemplateLegacyCompatibilityService _notificationCompatibility;
	private readonly ICommunicationReplyPageQuery _replyPages;

	public CommunicationAppService(
		IRepository<CommunicationCampaign, Guid> campaignRepository,
		IRepository<CommunicationTemplate, Guid> templateRepository,
		IRepository<ChannelProviderSetting, Guid> providerSettingRepository,
		IRepository<ConsentRecord, Guid> consentRecordRepository,
		IRepository<CommunicationRecipientSnapshot, Guid> recipientSnapshotRepository,
		IRepository<DeliveryAttempt, Guid> deliveryAttemptRepository,
		IRepository<CommunicationReply, Guid> replyRepository,
		IRepository<UsageLedgerEntry, Guid> usageLedgerRepository,
		IRepository<CommunicationApprovalRule, Guid> approvalRuleRepository,
		ICommunicationAudienceResolver audienceResolver,
		IEnumerable<ICommunicationChannelGateway> channelGateways,
		NotificationTemplateLegacyCompatibilityService notificationCompatibility,
		ICommunicationReplyPageQuery replyPages)
	{
		_campaignRepository = campaignRepository;
		_templateRepository = templateRepository;
		_providerSettingRepository = providerSettingRepository;
		_consentRecordRepository = consentRecordRepository;
		_recipientSnapshotRepository = recipientSnapshotRepository;
		_deliveryAttemptRepository = deliveryAttemptRepository;
		_replyRepository = replyRepository;
		_usageLedgerRepository = usageLedgerRepository;
		_approvalRuleRepository = approvalRuleRepository;
		_audienceResolver = audienceResolver;
		_channelGateways = channelGateways;
		_notificationCompatibility = notificationCompatibility;
		_replyPages = replyPages;
	}

	public async Task<CommunicationDashboardDto> GetDashboardAsync(Guid? academicYearId = null)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Dashboard.View);

		var operational = await GetGenericOperationalCountsAsync(academicYearId);
		var providerQuery = await _providerSettingRepository.GetQueryableAsync();
		var consentQuery = await _consentRecordRepository.GetQueryableAsync();
		var usageQuery = await FilterAnnouncementUsageAsync(await _usageLedgerRepository.GetQueryableAsync());
		if (academicYearId.HasValue)
		{
			var campaigns = await _campaignRepository.GetQueryableAsync();
			usageQuery = usageQuery.Where(entry => campaigns.Any(campaign => campaign.Id == entry.CampaignId
				&& campaign.AcademicYearId == academicYearId));
		}

		var recentUsageRows = await AsyncExecuter.ToListAsync(
			usageQuery
				.OrderByDescending(x => x.UsageDate)
				.ThenByDescending(x => x.CreationTime)
				.Take(8));

		return new CommunicationDashboardDto
		{
			TotalCampaigns = operational.Total,
			DraftCampaigns = operational.Draft,
			PendingApprovalCampaigns = operational.Pending,
			ScheduledCampaigns = operational.Scheduled,
			QueuedCampaigns = operational.Queued,
			SentCampaigns = operational.Sent,
			FailedCampaigns = operational.Failed,
			OpenReplies = operational.Replies,
			EnabledProviders = await AsyncExecuter.CountAsync(providerQuery.Where(x => x.IsEnabled && x.Status == CommunicationProviderStatus.Enabled)),
			ConsentOptInCount = await AsyncExecuter.CountAsync(consentQuery.Where(x => x.Status == CommunicationConsentStatus.OptedIn)),
			ConsentOptOutCount = await AsyncExecuter.CountAsync(consentQuery.Where(x => x.Status == CommunicationConsentStatus.OptedOut || x.Status == CommunicationConsentStatus.Revoked)),
			DeliveryAttemptCount = operational.Attempts,
			DeliveryFailureCount = operational.AttemptFailures,
			EstimatedCost = await SumEstimatedCostAsync(usageQuery),
			RecentUsage = recentUsageRows.Select(MapUsageLedgerEntry).ToList()
		};
	}

	public async Task<PagedResultDto<CommunicationCampaignDto>> GetCampaignsAsync(GetCommunicationCampaignListRequestDto input)
	{
		await CheckCampaignPolicyAsync(
			input.CampaignType,
			ShikshaMitraSubmodulePermissions.Communication.Campaigns.View,
			ShikshaMitraSubmodulePermissions.Communication.Announcements.View);

		var query = await ApplyFamilyCampaignScopeAsync(GenericCampaigns(await _campaignRepository.GetQueryableAsync()));
		query = await FilterCampaignAcademicYearAsync(query, input.AcademicYearId);

		if (!input.Search.IsNullOrWhiteSpace())
		{
			query = query.Where(x => x.Title.Contains(input.Search!) || (x.Subject != null && x.Subject.Contains(input.Search!)));
		}

		if (input.Status.HasValue)
		{
			query = query.Where(x => x.Status == input.Status.Value);
		}

		if (input.SourceModule.HasValue)
		{
			query = query.Where(x => x.SourceModule == input.SourceModule.Value);
		}

		if (!input.SourceEntityType.IsNullOrWhiteSpace())
		{
			query = query.Where(x => x.SourceEntityType == input.SourceEntityType);
		}

		if (input.SourceEntityId.HasValue)
		{
			query = query.Where(x => x.SourceEntityId == input.SourceEntityId.Value);
		}

		if (!input.CampaignType.IsNullOrWhiteSpace())
		{
			query = query.Where(x => x.CampaignType == input.CampaignType);
		}

		if (input.AcademicMediumId.HasValue)
		{
			query = query.Where(x => x.AcademicMediumId == input.AcademicMediumId);
		}

		var readOnlyAnnouncements = new HashSet<Guid>();
		query = await FilterAnnouncementScopeAsync(query, readOnlyAnnouncements);
		var totalCount = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(x => x.CreationTime)
				.Skip(input.SkipCount)
				.Take(input.MaxResultCount));

		var mapped = rows.Select(campaign => MapCampaign(campaign, canManageAnnouncement: !readOnlyAnnouncements.Contains(campaign.Id))).ToList();
		await EnrichCampaignSettingsAsync(mapped);
		await PopulateAnnouncementDeliveryCountsAsync(mapped.Where(row => IsAnnouncementCampaign(row.CampaignType)).ToList());
		return new PagedResultDto<CommunicationCampaignDto>(totalCount, mapped);
	}

	public async Task<AnnouncementWorklistResult> GetAnnouncementWorklistAsync(AnnouncementWorklistRequest input) =>
		await ReadAnnouncementWorklistAsync(input, null);

	internal Task<AnnouncementWorklistResult> ReadAnnouncementRegisterAsync(AnnouncementWorklistRequest input,
		CommunicationReportFilters filters) => ReadAnnouncementWorklistAsync(input, filters);

	private async Task<AnnouncementWorklistResult> ReadAnnouncementWorklistAsync(AnnouncementWorklistRequest input,
		CommunicationReportFilters? register)
	{
		await CheckCampaignPolicyAsync(
			"Announcement",
			ShikshaMitraSubmodulePermissions.Communication.Campaigns.View,
			ShikshaMitraSubmodulePermissions.Communication.Announcements.View);

		// A delivery can change status while the worklist loads. Read counts and rows from one snapshot.
		using var snapshot = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions
		{
			IsTransactional = true,
			IsolationLevel = IsolationLevel.Serializable
		}, requiresNew: true);
		var campaigns = GenericCampaigns(await _campaignRepository.GetQueryableAsync());
		campaigns = register == null
			? await ApplyFamilyCampaignScopeAsync(campaigns)
			: FilterAnnouncementRegisterDates(campaigns.Where(item => item.SourceEntityType != DecisionSource &&
				item.SourceEntityType != ReminderSource), register);
		campaigns = await FilterCampaignAcademicYearAsync(campaigns, input.AcademicYearId);
		campaigns = campaigns.Where(campaign => campaign.CampaignType == "Announcement");
		var search = input.Search?.Trim();
		if (!string.IsNullOrEmpty(search))
			campaigns = campaigns.Where(campaign => campaign.Title.Contains(search) ||
				(campaign.Subject != null && campaign.Subject.Contains(search)));
		var readOnlyAnnouncements = new HashSet<Guid>();
		campaigns = await FilterAnnouncementScopeAsync(campaigns, readOnlyAnnouncements);
		var academicScope = new AcademicAudienceFilter
		{
			BoardId = input.BoardId,
			MediumId = input.MediumId,
			ClassId = input.ClassId,
			DivisionId = input.DivisionId,
		};
		if (academicScope.IsActive)
		{
			var audienceScope = await LazyServiceProvider.LazyGetRequiredService<AcademicAudienceScopeReader>()
				.LoadAsync(input.AcademicYearId, academicScope);
			var candidates = await AsyncExecuter.ToListAsync(campaigns.Select(campaign =>
				new { campaign.Id, campaign.AudienceDefinitionJson, campaign.AcademicMediumId }));
			var scopedIds = candidates.Where(campaign => audienceScope.MatchesAnnouncement(
					Deserialize(campaign.AudienceDefinitionJson, new CommunicationAudienceDefinitionDto()),
					campaign.AcademicMediumId))
				.Select(campaign => campaign.Id).ToArray();
			if (scopedIds.Length == 0)
			{
				await snapshot.CompleteAsync();
				return new AnnouncementWorklistResult([], 0, []);
			}
			campaigns = campaigns.Where(campaign => Enumerable.Contains(scopedIds, campaign.Id));
		}

		var now = DateTimeOffset.UtcNow;
		// Keep this projection aligned with CommunicationCampaign.GetAnnouncementStatus.
		var classified = campaigns.Select(campaign => new
		{
			Campaign = campaign,
			Status = campaign.IsDeleted || campaign.Status == CommunicationCampaignStatus.Cancelled
				? "Deleted"
				: campaign.PublishedAt.HasValue || campaign.DeliveredCount > 0 || campaign.Status == CommunicationCampaignStatus.Sent ||
					campaign.Status == CommunicationCampaignStatus.Failed || campaign.Status == CommunicationCampaignStatus.PartiallyFailed ||
					(campaign.Status == CommunicationCampaignStatus.Scheduled || campaign.Status == CommunicationCampaignStatus.Queued ||
						campaign.Status == CommunicationCampaignStatus.Sending) && campaign.ScheduledAt <= now
					? (campaign.DueAt <= now ? "Completed" : "Delivered")
					: campaign.Status == CommunicationCampaignStatus.Scheduled || campaign.Status == CommunicationCampaignStatus.Queued ||
						campaign.Status == CommunicationCampaignStatus.Sending ? "Scheduled" : "Draft"
		});
		var filters = CommunicationColumnFilter.Read(input.ColumnFilters,
			"title", "type", "audience", "startDate", "endDate", "createdBy", "createdOn", "status");
		if (filters.Length > 0)
		{
			var candidates = await AsyncExecuter.ToListAsync(classified
				.OrderByDescending(row => row.Campaign.CreationTime).ThenBy(row => row.Campaign.Id));
			var filteredItems = candidates.Select(row =>
			{
				var dto = MapCampaign(row.Campaign, canManageAnnouncement: !readOnlyAnnouncements.Contains(row.Campaign.Id));
				dto.AnnouncementStatus = row.Status;
				return dto;
			}).ToList();
			await EnrichCampaignSettingsAsync(filteredItems);
			await PopulateAnnouncementDeliveryCountsAsync(filteredItems);
			var result = FilterAnnouncementWorklist(filteredItems, input, filters);
			await snapshot.CompleteAsync();
			return result;
		}

		var statusCounts = await AsyncExecuter.ToListAsync(classified.GroupBy(row => row.Status)
			.Select(group => new { Status = group.Key, Count = group.Count() }));
		var counts = statusCounts.ToDictionary(row => row.Status, row => row.Count);
		counts["All"] = statusCounts.Sum(row => row.Count) - counts.GetValueOrDefault("Deleted");
		var pendingAttempts = (await _deliveryAttemptRepository.GetQueryableAsync()).Where(attempt =>
			attempt.TenantId == CurrentTenant.Id && attempt.Status == CommunicationDeliveryStatus.Queued);
		var hasCompletedSending = await AsyncExecuter.AnyAsync(classified.Where(row => row.Status == "Completed" &&
			pendingAttempts.Any(attempt => attempt.CampaignId == row.Campaign.Id)));

		var status = string.IsNullOrEmpty(input.Status) ? "All" : input.Status;
		classified = status == "All"
			? classified.Where(row => row.Status != "Deleted")
			: classified.Where(row => row.Status == status);

		var totalCount = counts.GetValueOrDefault(status);
		var page = await AsyncExecuter.ToListAsync(classified
			.OrderByDescending(row => row.Campaign.CreationTime)
			.ThenBy(row => row.Campaign.Id)
			.Skip(input.SkipCount)
			.Take(input.MaxResultCount));
		var items = page.Select(row =>
		{
			var dto = MapCampaign(row.Campaign, canManageAnnouncement: !readOnlyAnnouncements.Contains(row.Campaign.Id));
			dto.AnnouncementStatus = row.Status;
			return dto;
		}).ToList();
		await EnrichCampaignSettingsAsync(items);
		await PopulateAnnouncementDeliveryCountsAsync(items);
		await snapshot.CompleteAsync();
		return new AnnouncementWorklistResult(items, totalCount, counts, hasCompletedSending);
	}

	private static IQueryable<CommunicationCampaign> FilterAnnouncementRegisterDates(
		IQueryable<CommunicationCampaign> campaigns, CommunicationReportFilters filters)
	{
		var start = filters.FromDate!.Value.ToDateTime(TimeOnly.MinValue);
		var end = filters.ToDate!.Value.AddDays(1).ToDateTime(TimeOnly.MinValue);
		var schoolOffset = TimeSpan.FromMinutes(330);
		var from = new DateTimeOffset(start, schoolOffset).ToUniversalTime();
		var to = new DateTimeOffset(end, schoolOffset).ToUniversalTime();
		var utcStart = from.UtcDateTime;
		var utcEnd = to.UtcDateTime;
		return filters.DateBasis switch
		{
			"created" => campaigns.Where(item => item.CreationTime >= utcStart && item.CreationTime < utcEnd),
			"scheduled" => campaigns.Where(item => item.ScheduledAt >= from && item.ScheduledAt < to),
			"due" => campaigns.Where(item => item.DueAt >= from && item.DueAt < to),
			_ => campaigns.Where(item => item.PublishedAt >= from && item.PublishedAt < to)
		};
	}

	public async Task<CommunicationCampaignDto> GetCampaignAsync(Guid id, Guid? academicYearId = null)
	{
		var campaign = await _campaignRepository.GetAsync(id);
		await CheckCampaignPolicyAsync(
			campaign.CampaignType,
			ShikshaMitraSubmodulePermissions.Communication.Campaigns.View,
			ShikshaMitraSubmodulePermissions.Communication.Announcements.View);
		var canManageAnnouncement = await RequireSelectedCampaignAcademicYearAsync(campaign, academicYearId, requireFullAnnouncementScope: false);
		if (NotificationCampaignTypes.IsWorkflowOwned(campaign.CampaignType)) throw new BusinessException(NotificationErrorCodes.UseWorkflow);
		await RequireFamilyApplicationAsync(campaign);
		var result = await MapCampaignWithSettingsAsync(campaign, canManageAnnouncement);
		if (IsAnnouncementCampaign(campaign.CampaignType))
			result.AnnouncementReceiptSummary = await GetAnnouncementReceiptSummaryAsync(campaign);
		return result;
	}

	public async Task<CommunicationCampaignDto> CreateCampaignAsync(CreateUpdateCommunicationCampaignDto input)
	{
		await CheckCampaignPolicyAsync(
			input.CampaignType,
			ShikshaMitraSubmodulePermissions.Communication.Campaigns.Add,
			ShikshaMitraSubmodulePermissions.Communication.Announcements.Add);
		RejectFamilyCampaignEditing(input.SourceEntityType);
		RejectInquiryAcknowledgementEditing(input.SourceEntityType);
		await RequireStoredCampaignAcademicYearAsync(input.AcademicYearId);
		await RequireAnnouncementInputScopeAsync(input);

		return await CreateCampaignCoreAsync(input);
	}

	private async Task<CommunicationCampaignDto> CreateCampaignCoreAsync(CreateUpdateCommunicationCampaignDto input)
	{
		await _notificationCompatibility.EnsureGenericWorkflowAsync(input.CampaignType, input.TemplateId);
		var campaign = new CommunicationCampaign(GuidGenerator.Create(), CurrentTenant.Id);
		await ValidateAnnouncementDraftTimingAsync(input);
		await ApplySettingReferencesAsync(campaign, input);
		await LazyServiceProvider.LazyGetRequiredService<GroupAudienceReferences>()
			.RequireAvailableAsync(CurrentTenant.Id, input.AcademicYearId, input.AudienceDefinition.GroupIds);
		ApplyCampaignInput(campaign, input);

		var preview = await BuildAudiencePreviewAsync(input.AudienceDefinition, campaign.AcademicYearId, rejectInvalidScope: true);
		campaign.RecipientCount = preview.TotalRecipientCount;
		campaign.EligibleRecipientCount = preview.EligibleRecipientCount;
		campaign.BlockedRecipientCount = preview.BlockedRecipientCount;
		campaign.ApprovalRequired = await RequiresApprovalAsync(campaign, preview.EligibleRecipientCount)
			|| input.ApprovalRequired;
		campaign.Status = campaign.ApprovalRequired
			? CommunicationCampaignStatus.PendingApproval
			: CommunicationCampaignStatus.Draft;

		await _campaignRepository.InsertAsync(campaign, autoSave: true);
		return await MapCampaignWithSettingsAsync(campaign);
	}

	public async Task<CommunicationCampaignDto> UpdateCampaignAsync(Guid id, CreateUpdateCommunicationCampaignDto input)
	{
		if (IsAnnouncementCampaign(input.CampaignType)) await LockAnnouncementPublicationAsync(id);
		var campaign = await _campaignRepository.GetAsync(id);
		await CheckCampaignPolicyAsync(
			campaign.CampaignType,
			ShikshaMitraSubmodulePermissions.Communication.Campaigns.Add,
			ShikshaMitraSubmodulePermissions.Communication.Announcements.Add);
		await RequireSelectedCampaignAcademicYearAsync(campaign, null);
		await _notificationCompatibility.EnsureGenericWorkflowAsync(campaign.CampaignType, campaign.TemplateId);
		await _notificationCompatibility.EnsureGenericWorkflowAsync(input.CampaignType, input.TemplateId);
		RejectFamilyCampaignEditing(campaign.SourceEntityType);
		RejectFamilyCampaignEditing(input.SourceEntityType);
		RejectInquiryAcknowledgementEditing(campaign.SourceEntityType);
		RejectInquiryAcknowledgementEditing(input.SourceEntityType);
		if (campaign.SourceEntityType == ParentRegistrationSource) throw new BusinessException("Communication:IntegrationCampaignReadOnly");

		if (campaign.PublishedAt.HasValue
			|| campaign.Status is CommunicationCampaignStatus.Queued
				or CommunicationCampaignStatus.Sending
				or CommunicationCampaignStatus.Sent
				or CommunicationCampaignStatus.PartiallyFailed
				or CommunicationCampaignStatus.Failed
				or CommunicationCampaignStatus.Cancelled)
		{
			throw new BusinessException("Communication:CampaignAlreadyPublished");
		}

		RequireCampaignUpdateYear(campaign.AcademicYearId, input);
		if (IsAnnouncementCampaign(campaign.CampaignType) != IsAnnouncementCampaign(input.CampaignType))
			throw new Volo.Abp.Authorization.AbpAuthorizationException();
		await RequireAnnouncementInputScopeAsync(input);
		await ValidateAnnouncementDraftTimingAsync(input);
		await ApplySettingReferencesAsync(campaign, input);
		await LazyServiceProvider.LazyGetRequiredService<GroupAudienceReferences>()
			.RequireAvailableAsync(CurrentTenant.Id, input.AcademicYearId, input.AudienceDefinition.GroupIds);
		ApplyCampaignInput(campaign, input);
		var preview = await BuildAudiencePreviewAsync(input.AudienceDefinition, campaign.AcademicYearId, rejectInvalidScope: true);
		campaign.RecipientCount = preview.TotalRecipientCount;
		campaign.EligibleRecipientCount = preview.EligibleRecipientCount;
		campaign.BlockedRecipientCount = preview.BlockedRecipientCount;
		campaign.ApprovalRequired = await RequiresApprovalAsync(campaign, preview.EligibleRecipientCount)
			|| input.ApprovalRequired;
		campaign.Status = campaign.ApprovalRequired
			? CommunicationCampaignStatus.PendingApproval
			: CommunicationCampaignStatus.Draft;
		campaign.ApprovedByUserId = null;
		campaign.ApprovedAt = null;
		campaign.RejectionReason = null;

		await _campaignRepository.UpdateAsync(campaign, autoSave: true);
		return await MapCampaignWithSettingsAsync(campaign);
	}

	public async Task DeleteCampaignAsync(Guid id, Guid? academicYearId = null)
	{
		await LockAnnouncementPublicationAsync(id);
		var campaign = await _campaignRepository.GetAsync(id);
		await CheckCampaignPolicyAsync(
			campaign.CampaignType,
			ShikshaMitraSubmodulePermissions.Communication.Campaigns.Delete,
			ShikshaMitraSubmodulePermissions.Communication.Announcements.Delete);
		await RequireSelectedCampaignAcademicYearAsync(campaign, academicYearId);
		await _notificationCompatibility.EnsureGenericWorkflowAsync(campaign.CampaignType, campaign.TemplateId);
		await RequireFamilyApplicationAsync(campaign, write: true);
		RejectInquiryAcknowledgementEditing(campaign.SourceEntityType);

		if (campaign.PublishedAt.HasValue || await HasCampaignHistoryAsync(id))
		{
			throw new BusinessException("Communication:CancelPublishedCampaign");
		}

		if (campaign.Status is not (CommunicationCampaignStatus.Draft or CommunicationCampaignStatus.PendingApproval or CommunicationCampaignStatus.Approved))
		{
			throw new BusinessException("Communication:CancelPublishedCampaign");
		}

		await DeleteCampaignChildrenAsync(id);
		await _campaignRepository.DeleteAsync(id);
	}

	public async Task<CommunicationAudiencePreviewDto> PreviewAudienceAsync(CommunicationAudienceDefinitionDto input, Guid? academicYearId = null)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Campaigns.View);
		await RequireStoredCampaignAcademicYearAsync(academicYearId);
		return await BuildAudiencePreviewAsync(input, academicYearId);
	}

	public async Task<CommunicationCampaignDto> SubmitForApprovalAsync(Guid id)
	{
		var campaign = await _campaignRepository.GetAsync(id);
		await CheckCampaignPolicyAsync(
			campaign.CampaignType,
			ShikshaMitraSubmodulePermissions.Communication.Campaigns.Add,
			ShikshaMitraSubmodulePermissions.Communication.Announcements.Add);
		await RequireSelectedCampaignAcademicYearAsync(campaign, null);
		await _notificationCompatibility.EnsureGenericWorkflowAsync(campaign.CampaignType, campaign.TemplateId);
		if (IsAdmissionFamilyCampaign(campaign.SourceEntityType))
			return await SubmitAdmissionFamilyCampaignForApprovalAsync(id);
		RejectInquiryAcknowledgementEditing(campaign.SourceEntityType);

		campaign.Status = CommunicationCampaignStatus.PendingApproval;
		campaign.RejectionReason = null;
		await _campaignRepository.UpdateAsync(campaign, autoSave: true);
		return await MapCampaignWithSettingsAsync(campaign);
	}

	public async Task<CommunicationCampaignDto> ApproveCampaignAsync(Guid id, CommunicationApprovalDto input)
	{
		var campaign = await _campaignRepository.GetAsync(id);
		await CheckCampaignPolicyAsync(
			campaign.CampaignType,
			ShikshaMitraSubmodulePermissions.Communication.Campaigns.Approve,
			ShikshaMitraSubmodulePermissions.Communication.Announcements.Approve);
		await RequireSelectedCampaignAcademicYearAsync(campaign, null);
		await _notificationCompatibility.EnsureGenericWorkflowAsync(campaign.CampaignType, campaign.TemplateId);
		await RequireFamilyApplicationAsync(campaign, write: true);
		if ((IsAdmissionFamilyCampaign(campaign.SourceEntityType) || campaign.SourceEntityType == InquiryAcknowledgementSource) &&
			campaign.Status != CommunicationCampaignStatus.PendingApproval)
			throw new BusinessException("Communication:ApprovalRequired");

		campaign.Status = CommunicationCampaignStatus.Approved;
		campaign.ApprovedByUserId = CurrentUser.Id;
		campaign.ApprovedAt = DateTimeOffset.UtcNow;
		campaign.RejectionReason = null;
		await _campaignRepository.UpdateAsync(campaign, autoSave: true);
		return await MapCampaignWithSettingsAsync(campaign);
	}

	public async Task<CommunicationCampaignDto> RejectCampaignAsync(Guid id, CommunicationApprovalDto input)
	{
		var campaign = await _campaignRepository.GetAsync(id);
		await CheckCampaignPolicyAsync(
			campaign.CampaignType,
			ShikshaMitraSubmodulePermissions.Communication.Campaigns.Approve,
			ShikshaMitraSubmodulePermissions.Communication.Announcements.Approve);
		await RequireSelectedCampaignAcademicYearAsync(campaign, null);
		await _notificationCompatibility.EnsureGenericWorkflowAsync(campaign.CampaignType, campaign.TemplateId);
		await RequireFamilyApplicationAsync(campaign, write: true);
		if (campaign.SourceEntityType == InquiryAcknowledgementSource && campaign.Status != CommunicationCampaignStatus.PendingApproval)
			throw new BusinessException("Communication:ApprovalRequired");

		campaign.Status = CommunicationCampaignStatus.Draft;
		campaign.ApprovedByUserId = null;
		campaign.ApprovedAt = null;
		campaign.RejectionReason = input.Reason;
		await _campaignRepository.UpdateAsync(campaign, autoSave: true);
		return await MapCampaignWithSettingsAsync(campaign);
	}

	public async Task<CommunicationCampaignDto> PublishCampaignAsync(Guid id, Guid? academicYearId = null)
	{
		await LockAnnouncementPublicationAsync(id);
		var campaign = await _campaignRepository.GetAsync(id);
		await CheckCampaignPolicyAsync(
			campaign.CampaignType,
			ShikshaMitraSubmodulePermissions.Communication.Campaigns.Send,
			ShikshaMitraSubmodulePermissions.Communication.Announcements.Send);
		await RequireSelectedCampaignAcademicYearAsync(campaign, academicYearId);
		RejectInquiryAcknowledgementEditing(campaign.SourceEntityType);

		return IsAdmissionFamilyCampaign(campaign.SourceEntityType)
			? await PublishAdmissionFamilyCampaignAsync(id) : await PublishCampaignCoreAsync(campaign);
	}

	private async Task<CommunicationCampaignDto> PublishCampaignCoreAsync(CommunicationCampaign campaign, string? privateLink = null,
		Guid? relatedInquiryId = null, bool scheduleFuture = false, DeliveryAttempt? acknowledgementRetry = null)
	{
		await _notificationCompatibility.EnsureGenericWorkflowAsync(campaign.CampaignType, campaign.TemplateId);
		var announcement = IsAnnouncementCampaign(campaign.CampaignType);
		var formats = announcement ? ReadAnnouncementFormats(campaign.AudienceDefinitionJson) : null;
		var channels = Deserialize(campaign.ChannelsJson, new List<CommunicationChannelType>()).Distinct().ToList();
		var audience = Deserialize(campaign.AudienceDefinitionJson, new CommunicationAudienceDefinitionDto());
		var manualAnnouncement = announcement && campaign.SourceModule == CommunicationSourceModule.Manual;
		if (manualAnnouncement)
			await RequireAnnouncementAudienceScopeAsync(campaign.AcademicYearId, audience, campaign.AcademicMediumId);
		if (manualAnnouncement && campaign.Status == CommunicationCampaignStatus.Cancelled)
			throw new UserFriendlyException("A removed announcement cannot be published.");
		if (manualAnnouncement && channels.Contains(CommunicationChannelType.Sms))
			throw new BusinessException(SmsUnavailableCode);
		DateTimeOffset? futurePublishAt = null;
		if (announcement)
		{
			if (campaign.SourceModule == CommunicationSourceModule.Manual && campaign.AcademicYearId.HasValue)
				await ValidateAnnouncementTimingAsync(campaign.AcademicYearId, campaign.ScheduledAt, campaign.DueAt);

			var now = DateTimeOffset.UtcNow;
			var validateCompose = manualAnnouncement && (formats != null || audience.AnnouncementAudienceMode != null);
			if (scheduleFuture || validateCompose)
				ValidateAnnouncementPublication(campaign, audience, channels.Count > 0, now, scheduleFuture, validateCompose);
			if (campaign.DueAt <= now)
				throw new BusinessException("Communication:AnnouncementDueTimePassed");
			if (campaign.ScheduledAt > now)
			{
				if (!scheduleFuture) throw new BusinessException("Communication:AnnouncementPublishTimeNotReached");
				futurePublishAt = campaign.ScheduledAt;
			}
		}

		if (campaign.SourceEntityType == ParentRegistrationSource && privateLink == null)
			throw new BusinessException("Communication:UseParentRegistrationDelivery");
		if (acknowledgementRetry == null && (campaign.PublishedAt.HasValue || await HasCampaignHistoryAsync(campaign.Id)))
		{
			throw new BusinessException("Communication:CampaignAlreadyPublished");
		}

		if (channels.Count == 0)
		{
			throw new BusinessException("Communication:ChannelRequired");
		}

		var announcementEmail = manualAnnouncement && channels.Contains(CommunicationChannelType.Email);
		var resolution = await ResolveAcademicAudienceAsync(campaign.Id, audience, campaign.AcademicYearId, announcementEmail,
			manualAnnouncement && !futurePublishAt.HasValue);
		if (resolution.BlockingIssues.Count > 0)
		{
			throw new BusinessException("Communication:AudienceResolverIncomplete")
				.WithData("Issues", string.Join("; ", resolution.BlockingIssues));
		}

		if ((campaign.SourceEntityType is ParentRegistrationSource or InquiryAcknowledgementSource || IsAdmissionFamilyCampaign(campaign.SourceEntityType)) &&
			(resolution.Recipients.Count != 1 || resolution.Recipients[0].Email != audience.ExplicitRecipients.Single().Email ||
			resolution.Recipients[0].RecipientId != audience.ExplicitRecipients.Single().RecipientId)) throw new BusinessException("Communication:RecipientChanged");
		if (resolution.Recipients.Count == 0)
		{
			throw new BusinessException("Communication:AudienceEmpty");
		}

		if ((campaign.ApprovalRequired || await RequiresApprovalAsync(campaign, resolution.Recipients.Count(x => x.IsEligible)))
			&& campaign.Status != CommunicationCampaignStatus.Approved
			&& !(acknowledgementRetry != null && campaign.ApprovedAt.HasValue)
			&& !(manualAnnouncement && campaign.Status == CommunicationCampaignStatus.Scheduled && campaign.ApprovedAt.HasValue))
		{
			throw new BusinessException("Communication:ApprovalRequired");
		}

		var useInbox = manualAnnouncement && channels.Contains(CommunicationChannelType.InApp);
		var providerChannels = useInbox ? channels.Where(channel => channel != CommunicationChannelType.InApp).ToList() : channels;
		var providers = announcementEmail
			? await GetAnnouncementProvidersAsync(providerChannels)
			: await GetEnabledProvidersAsync(providerChannels);
		if ((campaign.SourceEntityType is ParentRegistrationSource or InquiryAcknowledgementSource) && !providers.ContainsKey(CommunicationChannelType.Email))
		{
			var schoolEmail = await ParentRegistrationEmailProviderAsync();
			if (schoolEmail != null) providers[CommunicationChannelType.Email] = schoolEmail;
		}
		var missingProviderChannels = providerChannels.Where(channel => !providers.ContainsKey(channel)).ToList();
		if (missingProviderChannels.Count > 0)
		{
			throw new BusinessException("Communication:ProviderMissing")
				.WithData("Channels", string.Join(", ", missingProviderChannels));
		}

		await ValidateTemplateApprovalAsync(campaign, providers.Values);

		var gateways = providerChannels.ToDictionary(channel => channel, channel => GetGateway(channel, providers[channel].ProviderName));
		if (campaign.SourceEntityType == InquiryAcknowledgementSource && gateways[CommunicationChannelType.Email] is QueueOnlyCommunicationChannelGateway)
			throw new BusinessException("Communication:ProviderMissing");
		var emailDocuments = announcementEmail
			? Deserialize(campaign.AttachmentsJson, new List<CommunicationAttachmentDto>()) : [];
		var formatValues = formats == null && !useInbox && !announcementEmail ? null : new AnnouncementFormatValues(campaign.Title,
			AnnouncementFormatRenderer.PlainMessage(campaign.Body), NormalizeAnnouncementLink(campaign.LinkUrl), campaign.ScheduledAt,
			campaign.DueAt, "Aarav Shah", AnnouncementSchoolTimeZone, Personalization: AnnouncementFormatRenderer.ValidationFields,
			HasDocuments: emailDocuments.Count > 0, DocumentLinks: AnnouncementDocumentLinks(emailDocuments));
		if (formatValues != null || announcementEmail)
		{
			var configured = await ReadNotificationChannelsAsync();
			var unavailable = channels.Where(channel => channel == CommunicationChannelType.InApp && useInbox
				? !configured.Contains(channel)
				: (formats != null || channel == CommunicationChannelType.Email && announcementEmail) && (!configured.Contains(channel) ||
					gateways[channel] is QueueOnlyCommunicationChannelGateway)).ToList();
			if (unavailable.Count > 0)
				throw new UserFriendlyException($"Announcement delivery is unavailable for {string.Join(", ", unavailable.Select(NotificationChannelLabel))}.",
					code: "Communication:AnnouncementDeliveryUnavailable");
			if (formatValues != null)
				ValidateRenderedAnnouncementFormats(formats == null ? channels.Where(channel =>
					channel == CommunicationChannelType.InApp && useInbox || channel == CommunicationChannelType.Email && announcementEmail) : channels,
					formats ?? [], formatValues, requireContent: true);
		}

		var recipients = resolution.Recipients;
		var inboxAccounts = useInbox ? await AnnouncementInbox.ResolveAsync(recipients) : [];
		if (useInbox && channels.Count == 1 && inboxAccounts.Count == 0)
			throw new UserFriendlyException("No selected recipients have an active account for In-App delivery.",
				code: "Communication:AnnouncementAudienceUnreachable");
		if (futurePublishAt > DateTimeOffset.UtcNow)
			return await QueueAnnouncementAsync(campaign, futurePublishAt.Value);
		if (acknowledgementRetry != null)
		{
			var original = await _recipientSnapshotRepository.GetAsync(acknowledgementRetry.RecipientSnapshotId!.Value);
			var resolved = recipients.Single();
			if (original.CampaignId != campaign.Id || original.RecipientId != resolved.RecipientId ||
				!string.Equals(original.Email, resolved.Email, StringComparison.OrdinalIgnoreCase))
				throw new BusinessException("Communication:RecipientChanged");
			recipients = [original];
		}
		else
		{
			foreach (var recipient in recipients)
			{
				if (manualAnnouncement && resolution.AnnouncementFields.TryGetValue(recipient.Id, out var fields))
				{
					recipient.SetProperty("AnnouncementGrNumber", fields.GetValueOrDefault("student_gr_number"));
					recipient.SetProperty("AnnouncementClass", fields.GetValueOrDefault("student_class"));
					recipient.SetProperty("AnnouncementDivision", fields.GetValueOrDefault("student_division"));
				}
				await _recipientSnapshotRepository.InsertAsync(recipient);
			}
		}

		var attempts = new List<DeliveryAttempt>();
		var queuedAnnouncementEmails = new List<AnnouncementEmailDeliveryReference>();
		var sentAnnouncementDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var recipient in recipients)
		{
			foreach (var channel in channels)
			{
				var deliverToInbox = useInbox && channel == CommunicationChannelType.InApp;
				var provider = deliverToInbox ? null : providers[channel];
				var providerName = provider?.ProviderName ?? AnnouncementInboxDelivery.ProviderName;
				var inboxAccount = deliverToInbox ? inboxAccounts.GetValueOrDefault(recipient.Id) : null;
				var attempt = new DeliveryAttempt(GuidGenerator.Create(), CurrentTenant.Id)
				{
					CampaignId = campaign.Id,
					RecipientSnapshotId = recipient.Id,
					Channel = channel,
					ProviderName = providerName,
					Destination = deliverToInbox
						? inboxAccount?.UserId?.ToString() ?? string.Empty
						: audience.AnnouncementAudienceMode != null || announcementEmail && channel == CommunicationChannelType.Email
							? ResolveAnnouncementDestination(recipient, channel)
							: ResolveDestination(recipient, channel),
					QueuedAt = DateTimeOffset.UtcNow,
					AttemptNumber = acknowledgementRetry == null ? 1 : acknowledgementRetry.AttemptNumber + 1,
					CurrencyCode = "INR"
				};

				var destinationKey = $"{channel}:{attempt.Destination}";
				var deduplicate = deliverToInbox || audience.AnnouncementAudienceMode != null ||
					announcementEmail && channel == CommunicationChannelType.Email;
				if (deduplicate && sentAnnouncementDestinations.Contains(destinationKey))
					continue;

				if (attempt.Destination.IsNullOrWhiteSpace())
				{
					MarkAttemptSkipped(attempt, "DESTINATION_MISSING", "Recipient does not have a usable destination for this channel.");
				}
				else if ((campaign.SourceEntityType is InquiryQualificationSource or InquiryAcknowledgementSource or ParentRegistrationSource || IsAdmissionFamilyCampaign(campaign.SourceEntityType)) &&
					await HasWithdrawnInquiryConsentAsync(recipient, channel, attempt.Destination, relatedInquiryId))
				{
					MarkAttemptSkipped(attempt, "CONSENT_WITHDRAWN", "Recipient withdrew consent for inquiry notifications.");
				}
				else if (provider?.ConsentRequired == true && !await HasOptedInConsentAsync(recipient, channel, attempt.Destination))
				{
					MarkAttemptSkipped(attempt, "CONSENT_REQUIRED", "Recipient has no opt-in consent for this channel destination.");
				}
				else
				{
					var rendered = formatValues == null || formats == null && !deliverToInbox && !(announcementEmail && channel == CommunicationChannelType.Email) ? null : AnnouncementFormatRenderer.Render(channel,
						formats?.Find(format => format.Channel == channel), formatValues with
						{
							RecipientName = recipient.DisplayName,
							RecipientType = recipient.RecipientType,
							RecipientId = recipient.RecipientId,
							Recipient = RecipientPresentation.For(recipient),
							Personalization = resolution.AnnouncementFields.GetValueOrDefault(recipient.Id)
						},
						preview: false, requireContent: true);
					if (rendered?.Errors.Count > 0)
					{
						MarkAttemptSkipped(attempt, "ANNOUNCEMENT_FORMAT_INVALID", string.Join(" ", rendered.Errors));
						attempts.Add(attempt);
						await _deliveryAttemptRepository.InsertAsync(attempt);
						continue;
					}
					if (announcementEmail && channel == CommunicationChannelType.Email)
						sentAnnouncementDestinations.Add(destinationKey);
					var request = new CommunicationSendRequest
					{
						CampaignId = campaign.Id,
						RecipientSnapshotId = recipient.Id,
						Channel = channel,
						ProviderName = providerName,
						Destination = attempt.Destination,
						Subject = rendered == null || formats == null && announcementEmail && channel == CommunicationChannelType.Email
							? campaign.Subject ?? (announcementEmail && channel == CommunicationChannelType.Email ? campaign.Title : null)
							: rendered.Subject,
						Body = rendered?.Body ?? (announcementEmail && channel == CommunicationChannelType.Email
							? AnnouncementFormatRenderer.AppendDocumentLinks(campaign.Body, AnnouncementDocumentLinks(emailDocuments)) : campaign.Body),
						HtmlBody = announcementEmail && channel == CommunicationChannelType.Email && rendered != null
							? AnnouncementFormatRenderer.EmailHtml(formats == null && formatValues?.Link is { Length: > 0 } link
								? rendered.Body + "\n\n" + link : rendered.Body, formatValues?.DocumentLinks)
							: campaign.SourceEntityType == ParentRegistrationSource && privateLink != null &&
							string.Equals(providerName.Trim(), "SMTP", StringComparison.OrdinalIgnoreCase)
							? ParentRegistrationEmailContent.Html(recipient.DisplayName, campaign.SourceReference, privateLink) : null,
						LinkUrl = rendered == null ? privateLink ?? campaign.LinkUrl : null,
						LanguageCode = recipient.PreferredLanguageCode.IsNullOrWhiteSpace() ? campaign.LanguageCode : recipient.PreferredLanguageCode,
						AttemptNumber = attempt.AttemptNumber
					};
					var sendResult = inboxAccount != null
						? await AnnouncementInbox.SendAsync(campaign, inboxAccount, rendered!)
						: announcementEmail && channel == CommunicationChannelType.Email
							? AddQueuedAnnouncementEmail(queuedAnnouncementEmails, campaign, attempt, request, emailDocuments.Count > 0)
							: await gateways[channel].SendAsync(request);

					attempt.Status = sendResult.Status;
					attempt.ProviderMessageId = sendResult.ProviderMessageId;
					attempt.ErrorCode = sendResult.ErrorCode;
					attempt.ErrorMessage = sendResult.ErrorMessage;
					attempt.EstimatedCost = sendResult.EstimatedCost;
					attempt.CurrencyCode = sendResult.CurrencyCode;
					attempt.QueuedAt = sendResult.QueuedAt ?? attempt.QueuedAt;
					attempt.SentAt = sendResult.SentAt;
					if (deliverToInbox) attempt.DeliveredAt = sendResult.SentAt;
					if (deduplicate &&
						attempt.Status is CommunicationDeliveryStatus.Delivered or CommunicationDeliveryStatus.Sent or CommunicationDeliveryStatus.Queued)
						sentAnnouncementDestinations.Add(destinationKey);
				}

				attempts.Add(attempt);
				await _deliveryAttemptRepository.InsertAsync(attempt);
			}
		}

		foreach (var channelGroup in attempts.GroupBy(x => new { x.Channel, x.ProviderName }))
		{
			await _usageLedgerRepository.InsertAsync(new UsageLedgerEntry(GuidGenerator.Create(), CurrentTenant.Id)
			{
				CampaignId = campaign.Id,
				Channel = channelGroup.Key.Channel,
				ProviderName = channelGroup.Key.ProviderName ?? "Not configured",
				UsageDate = DateOnly.FromDateTime(DateTime.UtcNow),
				AttemptCount = channelGroup.Count(),
				DeliveredCount = channelGroup.Count(x => x.Status == CommunicationDeliveryStatus.Delivered),
				FailedCount = channelGroup.Count(x => x.Status is CommunicationDeliveryStatus.Failed or CommunicationDeliveryStatus.Bounced or CommunicationDeliveryStatus.Skipped),
				EstimatedCost = channelGroup.Sum(x => x.EstimatedCost ?? 0),
				CurrencyCode = "INR"
			});
		}

		campaign.PublishedAt ??= DateTimeOffset.UtcNow;
		campaign.RecipientCount = recipients.Count;
		campaign.EligibleRecipientCount = recipients.Count(x => x.IsEligible);
		campaign.BlockedRecipientCount = recipients.Count(x => !x.IsEligible);
		campaign.QueuedCount = attempts.Count(x => x.Status == CommunicationDeliveryStatus.Queued);
		campaign.DeliveredCount = attempts.Count(x => x.Status == CommunicationDeliveryStatus.Delivered);
		campaign.FailedCount = attempts.Count(x => x.Status is CommunicationDeliveryStatus.Failed or CommunicationDeliveryStatus.Bounced or CommunicationDeliveryStatus.Skipped);
		campaign.Status = CommunicationCampaignDeliveryStatusResolver.Resolve(attempts.Select(attempt => attempt.Status));

		await _campaignRepository.UpdateAsync(campaign, autoSave: true);
		await EnqueueAnnouncementEmailBatchesAsync(queuedAnnouncementEmails);
		return await MapCampaignWithSettingsAsync(campaign);
	}

	public async Task<CommunicationCampaignDto> CancelCampaignAsync(Guid id)
	{
		await LockAnnouncementPublicationAsync(id);
		var campaign = await _campaignRepository.GetAsync(id);
		await CheckCampaignPolicyAsync(
			campaign.CampaignType,
			ShikshaMitraSubmodulePermissions.Communication.Campaigns.Send,
			ShikshaMitraSubmodulePermissions.Communication.Announcements.Delete);
		await RequireSelectedCampaignAcademicYearAsync(campaign, null);
		await _notificationCompatibility.EnsureGenericWorkflowAsync(campaign.CampaignType, campaign.TemplateId);
		await RequireFamilyApplicationAsync(campaign, write: true);

		campaign.Status = CommunicationCampaignStatus.Cancelled;
		await _campaignRepository.UpdateAsync(campaign, autoSave: true);
		return await MapCampaignWithSettingsAsync(campaign);
	}

	public async Task<CommunicationCampaignDto> CloneCampaignAsync(Guid id, Guid? academicYearId = null)
	{
		var campaign = await _campaignRepository.GetAsync(id);
		await CheckCampaignPolicyAsync(
			campaign.CampaignType,
			ShikshaMitraSubmodulePermissions.Communication.Campaigns.Add,
			ShikshaMitraSubmodulePermissions.Communication.Announcements.Add);
		await RequireSelectedCampaignAcademicYearAsync(campaign, academicYearId);
		await _notificationCompatibility.EnsureGenericWorkflowAsync(campaign.CampaignType, campaign.TemplateId);
		RejectFamilyCampaignEditing(campaign.SourceEntityType);
		RejectInquiryAcknowledgementEditing(campaign.SourceEntityType);

		var clone = new CommunicationCampaign(GuidGenerator.Create(), CurrentTenant.Id)
		{
			AcademicMediumId = campaign.AcademicMediumId,
			AcademicYearId = campaign.AcademicYearId,
			SourceModule = campaign.SourceModule,
			SourceEntityType = campaign.SourceEntityType,
			SourceEntityId = campaign.SourceEntityId,
			SourceReference = campaign.SourceReference,
			CampaignType = campaign.CampaignType,
			Title = $"{campaign.Title} Copy",
			Subject = campaign.Subject,
			Body = campaign.Body,
			ImportanceLevel = campaign.ImportanceLevel,
			ApprovalRequired = campaign.ApprovalRequired,
			TemplateId = campaign.TemplateId,
			AudienceDefinitionJson = campaign.AudienceDefinitionJson,
			ChannelsJson = campaign.ChannelsJson,
			FallbackOrderJson = campaign.FallbackOrderJson,
			AttachmentsJson = campaign.AttachmentsJson,
			LinkUrl = campaign.LinkUrl,
			LanguageCode = campaign.LanguageCode,
			ScheduledAt = campaign.ScheduledAt,
			DueAt = campaign.DueAt,
			RequiresAcknowledgement = campaign.RequiresAcknowledgement
		};

		await ApplySettingReferencesAsync(clone, new CreateUpdateCommunicationCampaignDto
		{
			AcademicMediumId = clone.AcademicMediumId,
			ImportanceLevel = campaign.ImportanceLevel,
			PriorityId = campaign.PriorityId,
			AnnouncementTypeId = campaign.AnnouncementTypeId
		}, copying: true);
		await _campaignRepository.InsertAsync(clone, autoSave: true);
		return await MapCampaignWithSettingsAsync(clone);
	}

	public async Task<PagedResultDto<CommunicationTemplateDto>> GetTemplatesAsync(GetCommunicationTemplateListRequestDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Notification_Templates.View);

		using var includeTemplateTombstones = DataFilter.Disable<ISoftDelete>();
		var query = await _notificationCompatibility.ExcludeBoundTemplatesAsync(
			(await _templateRepository.GetQueryableAsync()).Where(x => !x.IsDeleted));

		if (input.AcademicMediumId.HasValue)
		{
			query = query.Where(x => x.AcademicMediumId == input.AcademicMediumId);
		}

		if (!input.Search.IsNullOrWhiteSpace())
		{
			query = query.Where(x => x.TemplateName.Contains(input.Search!) || x.Subject.Contains(input.Search!) || x.Body.Contains(input.Search!));
		}

		if (!input.LanguageCode.IsNullOrWhiteSpace())
		{
			query = query.Where(x => x.LanguageCode == input.LanguageCode);
		}

		if (!input.Category.IsNullOrWhiteSpace())
		{
			query = query.Where(x => x.Category == input.Category);
		}

		if (input.Channel.HasValue)
		{
			var channelName = input.Channel.Value.ToString();
			query = query.Where(x => x.ChannelsJson.Contains(channelName));
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(x => x.CreationTime)
				.Skip(input.SkipCount)
				.Take(input.MaxResultCount));

		return new PagedResultDto<CommunicationTemplateDto>(totalCount, rows.Select(MapTemplate).ToList());
	}

	public async Task<CommunicationTemplateDto> GetTemplateAsync(Guid id)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Notification_Templates.View);
		var template = await _templateRepository.GetAsync(id);
		await _notificationCompatibility.EnsureCanReadHeaderAsync(template.Id);
		return MapTemplate(template);
	}

	public async Task<CommunicationTemplateDto> CreateTemplateAsync(CreateUpdateCommunicationTemplateDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Notification_Templates.Add);

		var template = new CommunicationTemplate(GuidGenerator.Create(), CurrentTenant.Id);
		ApplyTemplateInput(template, input);
		await _templateRepository.InsertAsync(template, autoSave: true);
		return MapTemplate(template);
	}

	public async Task<CommunicationTemplateDto> UpdateTemplateAsync(Guid id, CreateUpdateCommunicationTemplateDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Notification_Templates.Add);

		var template = await _templateRepository.GetAsync(id);
		if (await _notificationCompatibility.TryAppendDraftAsync(template, input))
			return MapTemplate(await _templateRepository.GetAsync(id));
		ApplyTemplateInput(template, input);
		template.Version += 1;
		await _templateRepository.UpdateAsync(template, autoSave: true);
		return MapTemplate(template);
	}

	public async Task DeleteTemplateAsync(Guid id)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Notification_Templates.Delete);
		await _notificationCompatibility.EnsureCanDeleteHeaderAsync(id);
		await _templateRepository.DeleteAsync(id);
	}

	public async Task<PagedResultDto<ChannelProviderSettingDto>> GetProviderSettingsAsync(GetChannelProviderSettingListRequestDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ProviderSettings.View);

		var query = await _providerSettingRepository.GetQueryableAsync();

		if (!input.Search.IsNullOrWhiteSpace())
		{
			query = query.Where(x => x.ProviderName.Contains(input.Search!) || (x.SenderId != null && x.SenderId.Contains(input.Search!)));
		}

		if (input.Channel.HasValue)
		{
			query = query.Where(x => x.Channel == input.Channel);
		}

		if (input.Status.HasValue)
		{
			query = query.Where(x => x.Status == input.Status);
		}

		if (input.IsEnabled.HasValue)
		{
			query = query.Where(x => x.IsEnabled == input.IsEnabled);
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(
			query
				.OrderBy(x => x.Channel)
				.ThenBy(x => x.ProviderName)
				.Skip(input.SkipCount)
				.Take(input.MaxResultCount));

		return new PagedResultDto<ChannelProviderSettingDto>(totalCount, rows.Select(MapProviderSetting).ToList());
	}

	public async Task<ChannelProviderSettingDto> GetProviderSettingAsync(Guid id)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ProviderSettings.View);
		return MapProviderSetting(await _providerSettingRepository.GetAsync(id));
	}

	public async Task<ChannelProviderSettingDto> CreateProviderSettingAsync(CreateUpdateChannelProviderSettingDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ProviderSettings.Add);

		if (input.IsDefault)
		{
			await ClearDefaultProviderAsync(input.Channel);
		}

		var setting = new ChannelProviderSetting(GuidGenerator.Create(), CurrentTenant.Id);
		ApplyProviderSettingInput(setting, input);
		await _providerSettingRepository.InsertAsync(setting, autoSave: true);
		return MapProviderSetting(setting);
	}

	public async Task<ChannelProviderSettingDto> UpdateProviderSettingAsync(Guid id, CreateUpdateChannelProviderSettingDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ProviderSettings.Add);

		if (input.IsDefault)
		{
			await ClearDefaultProviderAsync(input.Channel, id);
		}

		var setting = await _providerSettingRepository.GetAsync(id);
		ApplyProviderSettingInput(setting, input);
		await _providerSettingRepository.UpdateAsync(setting, autoSave: true);
		return MapProviderSetting(setting);
	}

	public async Task DeleteProviderSettingAsync(Guid id)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ProviderSettings.Delete);
		await _providerSettingRepository.DeleteAsync(id);
	}

	public async Task<PagedResultDto<ConsentRecordDto>> GetConsentRecordsAsync(GetConsentRecordListRequestDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Consent.View);

		var query = await _consentRecordRepository.GetQueryableAsync();

		if (!input.Search.IsNullOrWhiteSpace())
		{
			query = query.Where(x => x.DisplayName.Contains(input.Search!) || x.Destination.Contains(input.Search!));
		}

		if (input.Channel.HasValue)
		{
			query = query.Where(x => x.Channel == input.Channel);
		}

		if (input.Status.HasValue)
		{
			query = query.Where(x => x.Status == input.Status);
		}

		if (!input.RecipientType.IsNullOrWhiteSpace())
		{
			query = query.Where(x => x.RecipientType == input.RecipientType);
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(x => x.CreationTime)
				.Skip(input.SkipCount)
				.Take(input.MaxResultCount));

		return new PagedResultDto<ConsentRecordDto>(totalCount, rows.Select(MapConsentRecord).ToList());
	}

	public async Task<ConsentRecordDto> UpsertConsentRecordAsync(CreateUpdateConsentRecordDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Consent.Add);

		var query = await _consentRecordRepository.GetQueryableAsync();
		var record = await AsyncExecuter.FirstOrDefaultAsync(
			query.Where(x =>
				x.Channel == input.Channel
				&& x.Destination == input.Destination
				&& x.RecipientType == input.RecipientType
				&& x.RecipientId == input.RecipientId));

		var isNew = record is null;
		if (record is null)
		{
			record = new ConsentRecord(GuidGenerator.Create(), CurrentTenant.Id);
			record.ConsentCapturedAt = DateTimeOffset.UtcNow;
		}

		record.RecipientType = input.RecipientType;
		record.RecipientId = input.RecipientId;
		record.DisplayName = input.DisplayName;
		record.Channel = input.Channel;
		record.Destination = input.Destination;
		record.Status = input.Status;
		record.Source = input.Source;
		record.Notes = input.Notes;

		if (input.Status == CommunicationConsentStatus.OptedIn)
		{
			record.ConsentCapturedAt ??= DateTimeOffset.UtcNow;
			record.RevokedAt = null;
		}
		else if (input.Status is CommunicationConsentStatus.OptedOut or CommunicationConsentStatus.Revoked)
		{
			record.RevokedAt = DateTimeOffset.UtcNow;
		}

		if (isNew)
		{
			await _consentRecordRepository.InsertAsync(record, autoSave: true);
		}
		else
		{
			await _consentRecordRepository.UpdateAsync(record, autoSave: true);
		}

		return MapConsentRecord(record);
	}

	public async Task<PagedResultDto<CommunicationApprovalRuleDto>> GetApprovalRulesAsync(GetCommunicationApprovalRuleListRequestDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ApprovalRules.View);

		var query = await _approvalRuleRepository.GetQueryableAsync();

		if (!input.Search.IsNullOrWhiteSpace())
		{
			query = query.Where(x => x.RuleName.Contains(input.Search!));
		}

		if (input.IsEnabled.HasValue)
		{
			query = query.Where(x => x.IsEnabled == input.IsEnabled);
		}

		if (!input.CampaignType.IsNullOrWhiteSpace())
		{
			query = query.Where(x => x.CampaignType == input.CampaignType);
		}

		if (input.SourceModule.HasValue)
		{
			query = query.Where(x => x.SourceModule == input.SourceModule);
		}

		if (input.Channel.HasValue)
		{
			query = query.Where(x => x.Channel == input.Channel);
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(x => x.IsEnabled)
				.ThenBy(x => x.RuleName)
				.Skip(input.SkipCount)
				.Take(input.MaxResultCount));

		return new PagedResultDto<CommunicationApprovalRuleDto>(totalCount, rows.Select(MapApprovalRule).ToList());
	}

	public async Task<CommunicationApprovalRuleDto> GetApprovalRuleAsync(Guid id)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ApprovalRules.View);
		return MapApprovalRule(await _approvalRuleRepository.GetAsync(id));
	}

	public async Task<CommunicationApprovalRuleDto> CreateApprovalRuleAsync(CreateUpdateCommunicationApprovalRuleDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ApprovalRules.Add);

		var rule = new CommunicationApprovalRule(GuidGenerator.Create(), CurrentTenant.Id);
		ApplyApprovalRuleInput(rule, input);
		await ApplyApprovalPriorityAsync(rule, input);
		await _approvalRuleRepository.InsertAsync(rule, autoSave: true);
		return MapApprovalRule(rule);
	}

	public async Task<CommunicationApprovalRuleDto> UpdateApprovalRuleAsync(Guid id, CreateUpdateCommunicationApprovalRuleDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ApprovalRules.Add);

		var rule = await _approvalRuleRepository.GetAsync(id);
		ApplyApprovalRuleInput(rule, input);
		await ApplyApprovalPriorityAsync(rule, input);
		await _approvalRuleRepository.UpdateAsync(rule, autoSave: true);
		return MapApprovalRule(rule);
	}

	public async Task DeleteApprovalRuleAsync(Guid id)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ApprovalRules.Delete);
		await _approvalRuleRepository.DeleteAsync(id);
	}

	public async Task<PagedResultDto<DeliveryAttemptDto>> GetDeliveryAttemptsAsync(GetDeliveryAttemptListRequestDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.History.View);

		using var archivedParents = DataFilter.Disable<ISoftDelete>();
		var query = (await GetGenericPayloadQueriesAsync(input.AcademicYearId)).Attempts;

		if (input.CampaignId.HasValue)
		{
			query = query.Where(x => x.CampaignId == input.CampaignId);
		}

		if (input.Channel.HasValue)
		{
			query = query.Where(x => x.Channel == input.Channel);
		}

		if (input.Status.HasValue)
		{
			query = query.Where(x => x.Status == input.Status);
		}
		var searchText = input.Search?.Trim();
		if (!string.IsNullOrEmpty(searchText))
		{
			var search = searchText.ToLowerInvariant();
			query = query.Where(x => x.CampaignId.ToString().Contains(search) ||
				x.Destination.ToLower().Contains(search) ||
				(x.ProviderName != null && x.ProviderName.ToLower().Contains(search)));
		}

		query = await ApplyDeliveryPerformanceFiltersAsync(query, input);
		var totalCount = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(x => x.CreationTime)
				.ThenByDescending(x => x.Id)
				.Skip(input.SkipCount)
				.Take(input.MaxResultCount));

		return new PagedResultDto<DeliveryAttemptDto>(totalCount, rows.Select(MapDeliveryAttempt).ToList());
	}

	public async Task<PagedResultDto<CommunicationReplyDto>> GetRepliesAsync(GetCommunicationReplyListRequestDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Inbox.View);

		using var archivedParents = DataFilter.Disable<ISoftDelete>();
		var query = (await GetGenericPayloadQueriesAsync(input.AcademicYearId)).Replies;

		if (input.CampaignId.HasValue)
		{
			query = query.Where(x => x.CampaignId == input.CampaignId);
		}

		if (input.Status.HasValue)
		{
			query = query.Where(x => x.Status == input.Status);
		}

		if (input.Channel.HasValue)
		{
			query = query.Where(x => x.Channel == input.Channel);
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var rows = await _replyPages.GetPageAsync(query, input.SkipCount, input.MaxResultCount);

		return new PagedResultDto<CommunicationReplyDto>(totalCount, rows.Select(MapReply).ToList());
	}

	public async Task<CommunicationReplyDto> CaptureReplyAsync(CaptureCommunicationReplyDto input, Guid? academicYearId = null)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Inbox.View);
		await EnsureGenericReplyReferencesAsync(input.CampaignId, input.DeliveryAttemptId, input.RecipientSnapshotId, academicYearId);

		var reply = new CommunicationReply(GuidGenerator.Create(), CurrentTenant.Id)
		{
			CampaignId = input.CampaignId,
			DeliveryAttemptId = input.DeliveryAttemptId,
			RecipientSnapshotId = input.RecipientSnapshotId,
			Channel = input.Channel,
			FromAddress = input.FromAddress,
			Body = input.Body,
			ReceivedAt = DateTimeOffset.UtcNow
		};

		await _replyRepository.InsertAsync(reply, autoSave: true);
		return MapReply(reply);
	}

	public async Task<CommunicationReplyDto> AssignReplyAsync(Guid id, AssignCommunicationReplyDto input, Guid? academicYearId = null)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Inbox.Assign);

		var reply = await _replyRepository.GetAsync(id);
		await EnsureGenericReplyReferencesAsync(reply.CampaignId, reply.DeliveryAttemptId, reply.RecipientSnapshotId, academicYearId);
		reply.AssignedToUserId = input.AssignedToUserId;
		reply.AssignedDepartment = input.AssignedDepartment;
		reply.Status = input.Status;
		reply.InternalNotes = input.InternalNotes;
		await _replyRepository.UpdateAsync(reply, autoSave: true);
		return MapReply(reply);
	}

	public async Task<PagedResultDto<UsageLedgerEntryDto>> GetUsageLedgerAsync(GetUsageLedgerListRequestDto input)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.UsageLedger.View);

		var query = await FilterAnnouncementUsageAsync(await _usageLedgerRepository.GetQueryableAsync());

		if (input.CampaignId.HasValue)
		{
			query = query.Where(x => x.CampaignId == input.CampaignId);
		}

		if (input.Channel.HasValue)
		{
			query = query.Where(x => x.Channel == input.Channel);
		}

		if (input.FromDate.HasValue)
		{
			query = query.Where(x => x.UsageDate >= input.FromDate.Value);
		}

		if (input.ToDate.HasValue)
		{
			query = query.Where(x => x.UsageDate <= input.ToDate.Value);
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(x => x.UsageDate)
				.ThenByDescending(x => x.CreationTime)
				.Skip(input.SkipCount)
				.Take(input.MaxResultCount));

		return new PagedResultDto<UsageLedgerEntryDto>(totalCount, rows.Select(MapUsageLedgerEntry).ToList());
	}

	public Task<List<CommunicationOptionDto>> GetChannelOptionsAsync()
	{
		return Task.FromResult(Enum.GetValues<CommunicationChannelType>()
			.Where(x => x != CommunicationChannelType.MobilePush)
			.Select(x => new CommunicationOptionDto
			{
				Id = ((int)x).ToString(),
				Name = x.ToString(),
				Label = x == CommunicationChannelType.InApp ? "In-App" : x.ToString()
			})
			.ToList());
	}

	public Task<List<CommunicationOptionDto>> GetImportanceLevelOptionsAsync()
	{
		return Task.FromResult(Enum.GetValues<CommunicationImportanceLevel>()
			.Select(x => new CommunicationOptionDto
			{
				Id = ((int)x).ToString(),
				Name = x.ToString(),
				Label = x.ToString()
			})
			.ToList());
	}

	private void ApplyCampaignInput(CommunicationCampaign campaign, CreateUpdateCommunicationCampaignDto input)
	{
		campaign.AcademicMediumId = input.AcademicMediumId;
		campaign.AcademicYearId = input.AcademicYearId;
		campaign.SourceModule = input.SourceModule;
		campaign.SourceEntityType = input.SourceEntityType.IsNullOrWhiteSpace() ? null : input.SourceEntityType.Trim();
		campaign.SourceEntityId = input.SourceEntityId;
		campaign.SourceReference = input.SourceReference.IsNullOrWhiteSpace() ? null : input.SourceReference.Trim();
		campaign.CampaignType = input.CampaignType.IsNullOrWhiteSpace() ? "Notification" : input.CampaignType.Trim();
		campaign.Title = input.Title.Trim();
		campaign.Subject = input.Subject;
		campaign.Body = input.Body;
		campaign.ApprovalRequired = input.ApprovalRequired;
		campaign.TemplateId = input.TemplateId;
		if (campaign.SourceModule == CommunicationSourceModule.Manual &&
			string.Equals(campaign.CampaignType, "Announcement", StringComparison.OrdinalIgnoreCase))
			ValidateAnnouncementMessage(input);
		campaign.AudienceDefinitionJson = StoreCampaignConfiguration(input, campaign.AudienceDefinitionJson);
		campaign.ChannelsJson = Serialize(input.Channels.Distinct().ToList());
		campaign.FallbackOrderJson = Serialize(input.FallbackOrder.Distinct().ToList());
		campaign.AttachmentsJson = Serialize(input.Attachments);
		campaign.LinkUrl = input.LinkUrl;
		campaign.LanguageCode = input.LanguageCode.IsNullOrWhiteSpace() ? "en" : input.LanguageCode.Trim();
		campaign.ScheduledAt = input.ScheduledAt?.ToUniversalTime();
		campaign.DueAt = string.Equals(campaign.CampaignType, "Announcement", StringComparison.OrdinalIgnoreCase)
			? input.DueAt?.ToUniversalTime() : null;

		campaign.RequiresAcknowledgement = input.RequiresAcknowledgement;
	}

	private void ApplyTemplateInput(CommunicationTemplate template, CreateUpdateCommunicationTemplateDto input)
	{
		template.AcademicMediumId = input.AcademicMediumId;
		template.TemplateName = input.TemplateName.Trim();
		template.TargetRole = input.TargetRole;
		template.Category = input.Category.IsNullOrWhiteSpace() ? "General" : input.Category.Trim();
		template.Subject = input.Subject;
		template.Body = input.Body;
		template.LanguageCode = input.LanguageCode.IsNullOrWhiteSpace() ? "en" : input.LanguageCode.Trim();
		template.ChannelsJson = Serialize(input.Channels.Distinct().ToList());
		template.VariablesJson = Serialize(input.Variables.Distinct().ToList());
		template.HashtagsJson = Serialize(input.Hashtags.Distinct().ToList());
		template.ApprovalStatus = input.ApprovalStatus;
		template.IsActive = input.IsActive;
	}

	private void ApplyProviderSettingInput(ChannelProviderSetting setting, CreateUpdateChannelProviderSettingDto input)
	{
		setting.Channel = input.Channel;
		if (setting.ProviderName != input.ProviderName)
		{
			setting.ProviderName = CommunicationSettingRules.ProviderName(input.ProviderName);
		}
		setting.SenderId = input.SenderId;
		setting.IsEnabled = input.IsEnabled;
		setting.IsDefault = input.IsDefault;
		setting.ConfigurationJson = input.ConfigurationJson;
		setting.SecretReference = input.SecretReference;
		setting.FallbackOrderJson = Serialize(input.FallbackOrder.Distinct().ToList());
		setting.DailyQuota = input.DailyQuota;
		setting.MonthlyQuota = input.MonthlyQuota;
		setting.ConsentRequired = input.ConsentRequired;
		setting.TemplateApprovalRequired = input.TemplateApprovalRequired;
		setting.Status = input.Status;
	}

	private static void ApplyApprovalRuleInput(CommunicationApprovalRule rule, CreateUpdateCommunicationApprovalRuleDto input)
	{
		rule.RuleName = input.RuleName.Trim();
		rule.IsEnabled = input.IsEnabled;
		rule.CampaignType = input.CampaignType.IsNullOrWhiteSpace() ? null : input.CampaignType.Trim();
		rule.SourceModule = input.SourceModule;
		rule.Channel = input.Channel;
		rule.MinimumAudienceSize = input.MinimumAudienceSize;
		rule.ImportanceLevel = input.ImportanceLevel;
		rule.RequiresApproval = input.RequiresApproval;
	}

	private static CommunicationCampaignDto MapCampaign(CommunicationCampaign campaign,
		bool canManageAnnouncement = true)
	{
		return new CommunicationCampaignDto
		{
			Id = campaign.Id,
			AcademicMediumId = campaign.AcademicMediumId,
			AcademicYearId = campaign.AcademicYearId,
			SourceModule = campaign.SourceModule,
			SourceEntityType = campaign.SourceEntityType,
			SourceEntityId = campaign.SourceEntityId,
			SourceReference = campaign.SourceReference,
			CampaignType = campaign.CampaignType,
			Title = campaign.Title,
			CanManageAnnouncement = IsAnnouncementCampaign(campaign.CampaignType) && canManageAnnouncement,
			CanEditAnnouncement = canManageAnnouncement && IsAnnouncementCampaign(campaign.CampaignType) && !campaign.IsDeleted &&
				!campaign.PublishedAt.HasValue && (campaign.Status is CommunicationCampaignStatus.Draft or CommunicationCampaignStatus.PendingApproval ||
				campaign.Status == CommunicationCampaignStatus.Scheduled && campaign.ScheduledAt > DateTimeOffset.UtcNow),
			Subject = campaign.Subject,
			Body = campaign.Body,
			ImportanceLevel = campaign.ImportanceLevel,
			PriorityId = campaign.PriorityId,
			Status = campaign.Status,
			ApprovalRequired = campaign.ApprovalRequired,
			ApprovedByUserId = campaign.ApprovedByUserId,
			ApprovedAt = campaign.ApprovedAt,
			RejectionReason = campaign.RejectionReason,
			TemplateId = campaign.TemplateId,
			AnnouncementTypeId = campaign.AnnouncementTypeId,
			AudienceDefinition = Deserialize(campaign.AudienceDefinitionJson, new CommunicationAudienceDefinitionDto()),
			ChannelFormats = IsAnnouncementCampaign(campaign.CampaignType) ? ReadAnnouncementFormats(campaign.AudienceDefinitionJson) : null,
			Channels = Deserialize(campaign.ChannelsJson, new List<CommunicationChannelType>()),
			FallbackOrder = Deserialize(campaign.FallbackOrderJson, new List<CommunicationChannelType>()),
			Attachments = Deserialize(campaign.AttachmentsJson, new List<CommunicationAttachmentDto>()),
			LinkUrl = campaign.LinkUrl,
			LanguageCode = campaign.LanguageCode,
			ScheduledAt = campaign.ScheduledAt,
			DueAt = campaign.DueAt,
			AnnouncementStatus = campaign.GetAnnouncementStatus(DateTimeOffset.UtcNow),
			PublishedAt = campaign.PublishedAt,
			RequiresAcknowledgement = campaign.RequiresAcknowledgement,
			RecipientCount = campaign.RecipientCount,
			EligibleRecipientCount = campaign.EligibleRecipientCount,
			BlockedRecipientCount = campaign.BlockedRecipientCount,
			QueuedCount = campaign.QueuedCount,
			DeliveredCount = campaign.DeliveredCount,
			FailedCount = campaign.FailedCount,
			CreatorId = IsAnnouncementCampaign(campaign.CampaignType) ? campaign.CreatorId : null,
			CreationTime = campaign.CreationTime
		};
	}

	private static CommunicationTemplateDto MapTemplate(CommunicationTemplate template)
	{
		return new CommunicationTemplateDto
		{
			Id = template.Id,
			AcademicMediumId = template.AcademicMediumId,
			TemplateName = template.TemplateName,
			TargetRole = template.TargetRole,
			Category = template.Category,
			Subject = template.Subject,
			Body = template.Body,
			LanguageCode = template.LanguageCode,
			Channels = Deserialize(template.ChannelsJson, new List<CommunicationChannelType>()),
			Variables = Deserialize(template.VariablesJson, new List<string>()),
			Hashtags = Deserialize(template.HashtagsJson, new List<string>()),
			ApprovalStatus = template.ApprovalStatus,
			Version = template.Version,
			IsActive = template.IsActive
		};
	}

	private static ChannelProviderSettingDto MapProviderSetting(ChannelProviderSetting setting)
	{
		return new ChannelProviderSettingDto
		{
			Id = setting.Id,
			Channel = setting.Channel,
			ProviderName = setting.ProviderName,
			SenderId = setting.SenderId,
			IsEnabled = setting.IsEnabled,
			IsDefault = setting.IsDefault,
			ConfigurationJson = setting.ConfigurationJson,
			SecretReference = setting.SecretReference,
			FallbackOrder = Deserialize(setting.FallbackOrderJson, new List<CommunicationChannelType>()),
			DailyQuota = setting.DailyQuota,
			MonthlyQuota = setting.MonthlyQuota,
			ConsentRequired = setting.ConsentRequired,
			TemplateApprovalRequired = setting.TemplateApprovalRequired,
			Status = setting.Status
		};
	}

	private static ConsentRecordDto MapConsentRecord(ConsentRecord record)
	{
		return new ConsentRecordDto
		{
			Id = record.Id,
			RecipientType = record.RecipientType,
			RecipientId = record.RecipientId,
			DisplayName = record.DisplayName,
			Channel = record.Channel,
			Destination = record.Destination,
			Status = record.Status,
			Source = record.Source,
			ConsentCapturedAt = record.ConsentCapturedAt,
			RevokedAt = record.RevokedAt,
			Notes = record.Notes
		};
	}

	private static CommunicationApprovalRuleDto MapApprovalRule(CommunicationApprovalRule rule)
	{
		return new CommunicationApprovalRuleDto
		{
			Id = rule.Id,
			RuleName = rule.RuleName,
			IsEnabled = rule.IsEnabled,
			CampaignType = rule.CampaignType,
			SourceModule = rule.SourceModule,
			Channel = rule.Channel,
			MinimumAudienceSize = rule.MinimumAudienceSize,
			ImportanceLevel = rule.ImportanceLevel,
			PriorityId = rule.PriorityId,
			RequiresApproval = rule.RequiresApproval,
			CreationTime = rule.CreationTime
		};
	}

	private static CommunicationRecipientSnapshotDto ToSampleRecipient(CommunicationExplicitRecipientDto recipient)
	{
		return new CommunicationRecipientSnapshotDto
		{
			RecipientType = recipient.RecipientType,
			RecipientId = recipient.RecipientId,
			UserId = recipient.UserId,
			DisplayName = recipient.DisplayName,
			Email = recipient.Email,
			MobileNumber = recipient.MobileNumber,
			PreferredLanguageCode = recipient.PreferredLanguageCode,
			IsParentDefault = recipient.IsParentDefault,
			IsEligible = !string.IsNullOrWhiteSpace(recipient.Email) || !string.IsNullOrWhiteSpace(recipient.MobileNumber) || recipient.UserId.HasValue,
			BlockedReason = string.IsNullOrWhiteSpace(recipient.Email) && string.IsNullOrWhiteSpace(recipient.MobileNumber) && !recipient.UserId.HasValue
				? "No channel destination is available."
				: null
		};
	}

	private static CommunicationRecipientSnapshotDto MapRecipientSnapshot(CommunicationRecipientSnapshot recipient)
	{
		return new CommunicationRecipientSnapshotDto
		{
			Id = recipient.Id,
			CampaignId = recipient.CampaignId,
			RecipientType = recipient.RecipientType,
			RecipientId = recipient.RecipientId,
			UserId = recipient.UserId,
			DisplayName = recipient.DisplayName,
			Email = recipient.Email,
			MobileNumber = recipient.MobileNumber,
			PreferredLanguageCode = recipient.PreferredLanguageCode,
			IsParentDefault = recipient.IsParentDefault,
			IsEligible = recipient.IsEligible,
			BlockedReason = recipient.BlockedReason
		};
	}

	private static DeliveryAttemptDto MapDeliveryAttempt(DeliveryAttempt attempt)
	{
		return new DeliveryAttemptDto
		{
			Id = attempt.Id,
			CampaignId = attempt.CampaignId,
			CreationTime = attempt.CreationTime,
			RecipientSnapshotId = attempt.RecipientSnapshotId,
			Channel = attempt.Channel,
			Destination = attempt.Destination,
			Status = attempt.Status,
			ProviderName = attempt.ProviderName,
			ProviderMessageId = attempt.ProviderMessageId,
			AttemptNumber = attempt.AttemptNumber,
			ErrorCode = attempt.ErrorCode,
			ErrorMessage = attempt.ErrorMessage,
			QueuedAt = attempt.QueuedAt,
			SentAt = attempt.SentAt,
			DeliveredAt = attempt.DeliveredAt,
			ReadAt = attempt.ReadAt,
			EstimatedCost = attempt.EstimatedCost,
			CurrencyCode = attempt.CurrencyCode
		};
	}

	private static CommunicationReplyDto MapReply(CommunicationReply reply)
	{
		return new CommunicationReplyDto
		{
			Id = reply.Id,
			CampaignId = reply.CampaignId,
			DeliveryAttemptId = reply.DeliveryAttemptId,
			RecipientSnapshotId = reply.RecipientSnapshotId,
			Channel = reply.Channel,
			FromAddress = reply.FromAddress,
			Body = reply.Body,
			ReceivedAt = reply.ReceivedAt,
			AssignedToUserId = reply.AssignedToUserId,
			AssignedDepartment = reply.AssignedDepartment,
			Status = reply.Status,
			InternalNotes = reply.InternalNotes
		};
	}

	private static UsageLedgerEntryDto MapUsageLedgerEntry(UsageLedgerEntry entry)
	{
		return new UsageLedgerEntryDto
		{
			Id = entry.Id,
			CampaignId = entry.CampaignId,
			Channel = entry.Channel,
			ProviderName = entry.ProviderName,
			UsageDate = entry.UsageDate,
			AttemptCount = entry.AttemptCount,
			DeliveredCount = entry.DeliveredCount,
			FailedCount = entry.FailedCount,
			EstimatedCost = entry.EstimatedCost,
			CurrencyCode = entry.CurrencyCode
		};
	}

	private async Task<Dictionary<CommunicationChannelType, ChannelProviderSetting>> GetEnabledProvidersAsync(List<CommunicationChannelType> channels)
	{
		if (channels.Count == 0)
			return [];

		var query = await _providerSettingRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(
			query
				.Where(x => channels.Contains(x.Channel) && x.IsEnabled && x.Status == CommunicationProviderStatus.Enabled)
				.OrderByDescending(x => x.IsDefault)
				.ThenByDescending(x => x.CreationTime));

		return rows
			.GroupBy(x => x.Channel)
			.ToDictionary(x => x.Key, x => x.First());
	}

	private async Task ValidateTemplateApprovalAsync(CommunicationCampaign campaign, IEnumerable<ChannelProviderSetting> providers)
	{
		if (!providers.Any(x => x.TemplateApprovalRequired))
		{
			return;
		}

		if (!campaign.TemplateId.HasValue)
		{
			throw new BusinessException("Communication:TemplateRequired");
		}

		var template = await _templateRepository.GetAsync(campaign.TemplateId.Value);
		if (template.ApprovalStatus != CommunicationTemplateApprovalStatus.Approved)
		{
			throw new BusinessException("Communication:TemplateApprovalRequired");
		}
	}

	private async Task<CommunicationAudiencePreviewDto> BuildAudiencePreviewAsync(CommunicationAudienceDefinitionDto input, Guid? academicYearId = null, bool rejectInvalidScope = false)
	{
		var resolution = await ResolveAcademicAudienceAsync(Guid.Empty, input, academicYearId);
		if (rejectInvalidScope && resolution.HasInvalidAcademicScope)
			throw new UserFriendlyException("Choose academic filters from the selected year and their parent levels.",
				code: "Communication:AnnouncementAudienceScopeInvalid");

		var total = resolution.Recipients.Count;
		var blocked = resolution.Recipients.Count(x => !x.IsEligible);

		return new CommunicationAudiencePreviewDto
		{
			GroupRecipientCount = resolution.GroupRecipientCount,
			ExplicitRecipientCount = resolution.ExplicitRecipientCount,
			FilterMatchedCount = resolution.FilterMatchedCount,
			TotalRecipientCount = total,
			EligibleRecipientCount = Math.Max(0, total - blocked),
			BlockedRecipientCount = blocked,
			ParentsFirst = input.ParentsFirst,
			CanPublish = total > 0 && resolution.BlockingIssues.Count == 0,
			Issues = resolution.Issues,
			BlockingIssues = resolution.BlockingIssues,
			SampleRecipients = resolution.Recipients.Take(10).Select(MapRecipientSnapshot).ToList()
		};
	}

	private async Task<bool> RequiresApprovalAsync(CommunicationCampaign campaign, int audienceSize)
	{
		var channels = Deserialize(campaign.ChannelsJson, new List<CommunicationChannelType>()).Distinct().ToList();
		var query = await _approvalRuleRepository.GetQueryableAsync();
		var rules = await AsyncExecuter.ToListAsync(query.Where(x => x.IsEnabled && x.RequiresApproval));

		return rules.Any(rule => ApprovalRuleMatches(rule, campaign.CampaignType, campaign.SourceModule,
			campaign.ImportanceLevel, channels, audienceSize, campaign.PriorityId));
	}

	internal static bool ApprovalRuleMatches(
		CommunicationApprovalRule rule,
		string campaignType,
		CommunicationSourceModule sourceModule,
		CommunicationImportanceLevel importance,
		IReadOnlyCollection<CommunicationChannelType> channels,
		int audienceSize, Guid? priorityId = null)
	{
		return (rule.CampaignType.IsNullOrWhiteSpace() || string.Equals(rule.CampaignType, campaignType, StringComparison.OrdinalIgnoreCase))
			&& (!rule.SourceModule.HasValue || rule.SourceModule == sourceModule)
			&& (!rule.Channel.HasValue || channels.Contains(rule.Channel.Value))
			&& (!rule.MinimumAudienceSize.HasValue || audienceSize >= rule.MinimumAudienceSize.Value)
			&& (rule.ImportanceLevel is { } threshold
				? importance >= threshold
				: !rule.PriorityId.HasValue || rule.PriorityId == priorityId);
	}

	private async Task<bool> HasCampaignHistoryAsync(Guid campaignId)
	{
		var deliveryQuery = await _deliveryAttemptRepository.GetQueryableAsync();
		if (await AsyncExecuter.AnyAsync(deliveryQuery.Where(x => x.CampaignId == campaignId)))
		{
			return true;
		}

		var usageQuery = await _usageLedgerRepository.GetQueryableAsync();
		if (await AsyncExecuter.AnyAsync(usageQuery.Where(x => x.CampaignId == campaignId)))
		{
			return true;
		}

		var replyQuery = await _replyRepository.GetQueryableAsync();
		if (await AsyncExecuter.AnyAsync(replyQuery.Where(x => x.CampaignId == campaignId)))
		{
			return true;
		}

		var recipientQuery = await _recipientSnapshotRepository.GetQueryableAsync();
		return await AsyncExecuter.AnyAsync(recipientQuery.Where(x => x.CampaignId == campaignId));
	}

	private ICommunicationChannelGateway GetGateway(CommunicationChannelType channel, string providerName)
	{
		return _channelGateways.FirstOrDefault(x => x is not QueueOnlyCommunicationChannelGateway && x.CanHandle(channel, providerName))
			?? _channelGateways.FirstOrDefault(x => x.CanHandle(channel, providerName))
			?? throw new BusinessException("Communication:GatewayMissing")
				.WithData("Channel", channel.ToString())
				.WithData("ProviderName", providerName);
	}

	private static string ResolveDestination(CommunicationRecipientSnapshot recipient, CommunicationChannelType channel)
	{
		return channel switch
		{
			CommunicationChannelType.WhatsApp or CommunicationChannelType.Sms => recipient.MobileNumber ?? string.Empty,
			CommunicationChannelType.Email => recipient.Email ?? string.Empty,
			CommunicationChannelType.InApp => recipient.UserId?.ToString() ?? recipient.RecipientId?.ToString() ?? string.Empty,
			_ => string.Empty
		};
	}

	private async Task<bool> HasOptedInConsentAsync(CommunicationRecipientSnapshot recipient, CommunicationChannelType channel, string destination)
	{
		if (channel == CommunicationChannelType.InApp)
		{
			return true;
		}

		var query = await _consentRecordRepository.GetQueryableAsync();
		return await AsyncExecuter.AnyAsync(query.Where(x =>
			x.Channel == channel
			&& x.Destination == destination
			&& x.Status == CommunicationConsentStatus.OptedIn
			&& (x.RecipientId == recipient.RecipientId || recipient.RecipientId == null)));
	}

	private async Task DeleteCampaignChildrenAsync(Guid campaignId)
	{
		await DeleteRowsAsync(_deliveryAttemptRepository, x => x.CampaignId == campaignId);
		await DeleteRowsAsync(_usageLedgerRepository, x => x.CampaignId == campaignId);
		await DeleteRowsAsync(_recipientSnapshotRepository, x => x.CampaignId == campaignId);
	}

	private async Task DeleteRowsAsync<TEntity>(IRepository<TEntity, Guid> repository, System.Linq.Expressions.Expression<Func<TEntity, bool>> predicate)
		where TEntity : class, Volo.Abp.Domain.Entities.IEntity<Guid>
	{
		var query = await repository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(query.Where(predicate));
		foreach (var row in rows)
		{
			await repository.DeleteAsync(row);
		}
	}

	private async Task ClearDefaultProviderAsync(CommunicationChannelType channel, Guid? exceptId = null)
	{
		var query = await _providerSettingRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(query.Where(x => x.Channel == channel && x.IsDefault && x.Id != exceptId));
		foreach (var row in rows)
		{
			row.IsDefault = false;
			await _providerSettingRepository.UpdateAsync(row);
		}
	}

	private static void MarkAttemptSkipped(DeliveryAttempt attempt, string errorCode, string errorMessage)
	{
		attempt.Status = CommunicationDeliveryStatus.Skipped;
		attempt.ErrorCode = errorCode;
		attempt.ErrorMessage = errorMessage;
	}

	private Task CheckCampaignPolicyAsync(string? campaignType, string campaignPermission, string announcementPermission)
	{
		return CheckPolicyAsync(IsAnnouncementCampaign(campaignType) ? announcementPermission : campaignPermission);
	}

	private static bool IsAnnouncementCampaign(string? campaignType)
	{
		return string.Equals(campaignType?.Trim(), "Announcement", StringComparison.OrdinalIgnoreCase);
	}

	private static List<CommunicationExplicitRecipientDto> NormalizeExplicitRecipients(List<CommunicationExplicitRecipientDto> recipients)
	{
		return recipients
			.Where(x => !x.DisplayName.IsNullOrWhiteSpace() || x.RecipientId.HasValue || x.UserId.HasValue || !x.Email.IsNullOrWhiteSpace() || !x.MobileNumber.IsNullOrWhiteSpace())
			.Select(x => new CommunicationExplicitRecipientDto
			{
				RecipientType = x.RecipientType.IsNullOrWhiteSpace() ? "ParentGuardian" : x.RecipientType.Trim(),
				RecipientId = x.RecipientId,
				UserId = x.UserId,
				DisplayName = x.DisplayName.IsNullOrWhiteSpace() ? x.Email ?? x.MobileNumber ?? "Recipient" : x.DisplayName.Trim(),
				Email = x.Email?.Trim(),
				MobileNumber = x.MobileNumber?.Trim(),
				PreferredLanguageCode = x.PreferredLanguageCode.IsNullOrWhiteSpace() ? "en" : x.PreferredLanguageCode.Trim(),
				IsParentDefault = x.IsParentDefault
			})
			.ToList();
	}

	private static string BuildChannelEligibilityJson(string? email, string? mobileNumber, Guid? userId)
	{
		return Serialize(new Dictionary<CommunicationChannelType, bool>
		{
			[CommunicationChannelType.WhatsApp] = !mobileNumber.IsNullOrWhiteSpace(),
			[CommunicationChannelType.Sms] = !mobileNumber.IsNullOrWhiteSpace(),
			[CommunicationChannelType.Email] = !email.IsNullOrWhiteSpace(),
			[CommunicationChannelType.InApp] = userId.HasValue
		});
	}

	private async Task<decimal> SumEstimatedCostAsync(IQueryable<UsageLedgerEntry> query)
	{
		var rows = await AsyncExecuter.ToListAsync(query.Select(x => x.EstimatedCost));
		return rows.Sum();
	}

	private static string Serialize<T>(T value)
	{
		return JsonSerializer.Serialize(value, JsonOptions);
	}

	private static T Deserialize<T>(string? value, T fallback)
	{
		if (value.IsNullOrWhiteSpace())
		{
			return fallback;
		}

		try
		{
			return JsonSerializer.Deserialize<T>(value, JsonOptions) ?? fallback;
		}
		catch (JsonException)
		{
			return fallback;
		}
	}
}
