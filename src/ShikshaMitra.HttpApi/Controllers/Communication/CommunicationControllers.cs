using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Communication;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Communication;

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/campaigns")]
public class CommunicationCampaignController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet]
	public Task<PagedResultDto<CommunicationCampaignDto>> GetListAsync([FromQuery] GetCommunicationCampaignListRequestDto input)
	{
		return appService.GetCampaignsAsync(input);
	}

	[HttpGet("{id}")]
	public Task<CommunicationCampaignDto> GetAsync(Guid id, [FromQuery] Guid? academicYearId = null)
	{
		return appService.GetCampaignAsync(id, academicYearId);
	}

	[HttpPost]
	public Task<CommunicationCampaignDto> CreateAsync([FromBody] CreateUpdateCommunicationCampaignDto input)
	{
		return appService.CreateCampaignAsync(input);
	}

	[HttpPut("{id}")]
	public Task<CommunicationCampaignDto> UpdateAsync(Guid id, [FromBody] CreateUpdateCommunicationCampaignDto input)
	{
		return appService.UpdateCampaignAsync(id, input);
	}

	[HttpDelete("{id}")]
	public Task DeleteAsync(Guid id, [FromQuery] Guid? academicYearId = null)
	{
		return appService.DeleteCampaignAsync(id, academicYearId);
	}

	[HttpGet("audience/groups")]
	public Task<PagedResultDto<CommunicationGroupAudienceDto>> GetGroupAudienceAsync(
		[FromQuery] CommunicationAcademicAudienceRequestDto input) => appService.GetGroupAudienceAsync(input);

	[HttpGet("audience/students")]
	public Task<PagedResultDto<CommunicationStudentAudienceDto>> GetStudentAudienceAsync(
		[FromQuery] CommunicationAcademicAudienceRequestDto input) => appService.GetStudentAudienceAsync(input);

	[HttpPost("audience/preview")]
	public Task<CommunicationAudiencePreviewDto> PreviewAudienceAsync([FromBody] CommunicationAudienceDefinitionDto input, [FromQuery] Guid? academicYearId = null)
	{
		return appService.PreviewAudienceAsync(input, academicYearId);
	}

	[HttpPut("{id}/submit-for-approval")]
	public Task<CommunicationCampaignDto> SubmitForApprovalAsync(Guid id)
	{
		return appService.SubmitForApprovalAsync(id);
	}

	[HttpPut("{id}/approve")]
	public Task<CommunicationCampaignDto> ApproveAsync(Guid id, [FromBody] CommunicationApprovalDto input)
	{
		return appService.ApproveCampaignAsync(id, input);
	}

	[HttpPut("{id}/reject")]
	public Task<CommunicationCampaignDto> RejectAsync(Guid id, [FromBody] CommunicationApprovalDto input)
	{
		return appService.RejectCampaignAsync(id, input);
	}

	[HttpPut("{id}/publish")]
	public Task<CommunicationCampaignDto> PublishAsync(Guid id, [FromQuery] Guid? academicYearId = null)
	{
		return appService.PublishCampaignAsync(id, academicYearId);
	}

	[HttpPut("{id}/cancel")]
	public Task<CommunicationCampaignDto> CancelAsync(Guid id)
	{
		return appService.CancelCampaignAsync(id);
	}

	[HttpPost("{id}/clone")]
	public Task<CommunicationCampaignDto> CloneAsync(Guid id, [FromQuery] Guid? academicYearId = null)
	{
		return appService.CloneCampaignAsync(id, academicYearId);
	}
}

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/templates")]
public class CommunicationTemplateController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet]
	public Task<PagedResultDto<CommunicationTemplateDto>> GetListAsync([FromQuery] GetCommunicationTemplateListRequestDto input)
	{
		return appService.GetTemplatesAsync(input);
	}

	[HttpGet("{id}")]
	public Task<CommunicationTemplateDto> GetAsync(Guid id)
	{
		return appService.GetTemplateAsync(id);
	}

	[HttpPost]
	public Task<CommunicationTemplateDto> CreateAsync([FromBody] CreateUpdateCommunicationTemplateDto input)
	{
		return appService.CreateTemplateAsync(input);
	}

	[HttpPut("{id}")]
	public Task<CommunicationTemplateDto> UpdateAsync(Guid id, [FromBody] CreateUpdateCommunicationTemplateDto input)
	{
		return appService.UpdateTemplateAsync(id, input);
	}

	[HttpDelete("{id}")]
	public Task DeleteAsync(Guid id)
	{
		return appService.DeleteTemplateAsync(id);
	}
}

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/provider-settings")]
public class CommunicationProviderSettingsController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet]
	public Task<PagedResultDto<ChannelProviderSettingDto>> GetListAsync([FromQuery] GetChannelProviderSettingListRequestDto input)
	{
		return appService.GetProviderSettingsAsync(input);
	}

	[HttpGet("{id}")]
	public Task<ChannelProviderSettingDto> GetAsync(Guid id)
	{
		return appService.GetProviderSettingAsync(id);
	}

	[HttpPost]
	public Task<ChannelProviderSettingDto> CreateAsync([FromBody] CreateUpdateChannelProviderSettingDto input)
	{
		return appService.CreateProviderSettingAsync(input);
	}

	[HttpPut("{id}")]
	public Task<ChannelProviderSettingDto> UpdateAsync(Guid id, [FromBody] CreateUpdateChannelProviderSettingDto input)
	{
		return appService.UpdateProviderSettingAsync(id, input);
	}

	[HttpDelete("{id}")]
	public Task DeleteAsync(Guid id)
	{
		return appService.DeleteProviderSettingAsync(id);
	}
}

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/consent-records")]
public class CommunicationConsentController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet]
	public Task<PagedResultDto<ConsentRecordDto>> GetListAsync([FromQuery] GetConsentRecordListRequestDto input)
	{
		return appService.GetConsentRecordsAsync(input);
	}

	[HttpPost]
	public Task<ConsentRecordDto> UpsertAsync([FromBody] CreateUpdateConsentRecordDto input)
	{
		return appService.UpsertConsentRecordAsync(input);
	}
}

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/approval-rules")]
public class CommunicationApprovalRulesController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet]
	public Task<PagedResultDto<CommunicationApprovalRuleDto>> GetListAsync([FromQuery] GetCommunicationApprovalRuleListRequestDto input)
	{
		return appService.GetApprovalRulesAsync(input);
	}

	[HttpGet("{id}")]
	public Task<CommunicationApprovalRuleDto> GetAsync(Guid id)
	{
		return appService.GetApprovalRuleAsync(id);
	}

	[HttpPost]
	public Task<CommunicationApprovalRuleDto> CreateAsync([FromBody] CreateUpdateCommunicationApprovalRuleDto input)
	{
		return appService.CreateApprovalRuleAsync(input);
	}

	[HttpPut("{id}")]
	public Task<CommunicationApprovalRuleDto> UpdateAsync(Guid id, [FromBody] CreateUpdateCommunicationApprovalRuleDto input)
	{
		return appService.UpdateApprovalRuleAsync(id, input);
	}

	[HttpDelete("{id}")]
	public Task DeleteAsync(Guid id)
	{
		return appService.DeleteApprovalRuleAsync(id);
	}
}

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/delivery-attempts")]
public class CommunicationDeliveryController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet]
	public Task<PagedResultDto<DeliveryAttemptDto>> GetListAsync([FromQuery] GetDeliveryAttemptListRequestDto input)
	{
		return appService.GetDeliveryAttemptsAsync(input);
	}
}

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/replies")]
public class CommunicationRepliesController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet]
	public Task<PagedResultDto<CommunicationReplyDto>> GetListAsync([FromQuery] GetCommunicationReplyListRequestDto input)
	{
		return appService.GetRepliesAsync(input);
	}

	[HttpPost]
	public Task<CommunicationReplyDto> CaptureAsync([FromBody] CaptureCommunicationReplyDto input, [FromQuery] Guid? academicYearId = null)
	{
		return appService.CaptureReplyAsync(input, academicYearId);
	}

	[HttpPut("{id}/assign")]
	public Task<CommunicationReplyDto> AssignAsync(Guid id, [FromBody] AssignCommunicationReplyDto input, [FromQuery] Guid? academicYearId = null)
	{
		return appService.AssignReplyAsync(id, input, academicYearId);
	}
}

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/usage-ledger")]
public class CommunicationUsageController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet]
	public Task<PagedResultDto<UsageLedgerEntryDto>> GetListAsync([FromQuery] GetUsageLedgerListRequestDto input)
	{
		return appService.GetUsageLedgerAsync(input);
	}
}

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/dashboard")]
public class CommunicationDashboardController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet]
	public Task<CommunicationDashboardDto> GetAsync([FromQuery] Guid? academicYearId)
	{
		return appService.GetDashboardAsync(academicYearId);
	}

	[HttpGet("delivery-performance")]
	public Task<CommunicationDeliveryPerformanceDto> GetDeliveryPerformanceAsync([FromQuery] Guid academicYearId,
		[FromQuery] DateOnly? fromDate = null, [FromQuery] DateOnly? toDate = null)
	{
		return appService.GetDeliveryPerformanceAsync(academicYearId, fromDate, toDate);
	}
}

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/notifications")]
public class NotificationsController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet]
	public Task<PagedResultDto<CommunicationCampaignDto>> GetListAsync([FromQuery] LegacyCommunicationListRequest input)
	{
		return appService.GetCampaignsAsync(input.ToCampaignRequest("Notification"));
	}

	[HttpPost]
	public Task<CommunicationCampaignDto> CreateAsync([FromQuery] Guid? academicMediumId, [FromQuery] Guid? academicYearId, [FromBody] LegacyCampaignDraftDto input)
	{
		return appService.CreateCampaignAsync(input.ToCampaignInput(academicMediumId, "Notification", academicYearId));
	}

	[HttpGet("{id}")]
	public Task<CommunicationCampaignDto> GetAsync(Guid id, [FromQuery] Guid? academicYearId = null)
	{
		return appService.GetCampaignAsync(id, academicYearId);
	}

	[HttpGet("{id}/step-one")]
	public async Task<object> GetStepOneAsync(Guid id, [FromQuery] Guid? academicYearId = null)
	{
		var campaign = await appService.GetCampaignAsync(id, academicYearId);
		return new
		{
			campaign.AudienceDefinition,
			members = campaign.AudienceDefinition.ExplicitRecipients,
			campaign.RecipientCount,
			campaign.EligibleRecipientCount,
			campaign.BlockedRecipientCount
		};
	}

	[HttpGet("{id}/step-two")]
	public async Task<object> GetStepTwoAsync(Guid id, [FromQuery] Guid? academicYearId = null)
	{
		var campaign = await appService.GetCampaignAsync(id, academicYearId);
		return new
		{
			channels = campaign.Channels.Select(LegacyCommunicationMapper.ToChannelLabel).ToList(),
			fallbackOrder = campaign.FallbackOrder.Select(LegacyCommunicationMapper.ToChannelLabel).ToList()
		};
	}

	[HttpGet("{id}/step-three")]
	public async Task<object> GetStepThreeAsync(Guid id, [FromQuery] Guid? academicYearId = null)
	{
		var campaign = await appService.GetCampaignAsync(id, academicYearId);
		return new
		{
			messageDetails = new
			{
				subject = campaign.Subject,
				message = campaign.Body,
				priorityId = campaign.PriorityId,
				priorityName = campaign.PriorityName,
				priorityBadgeColor = campaign.PriorityBadgeColor,
				importanceLevel = campaign.ImportanceLevel,
				selectedTemplate = new
				{
					id = campaign.TemplateId,
					subject = campaign.Subject,
					message = campaign.Body
				}
			}
		};
	}

	[HttpPut("{id}/audience")]
	public async Task<CommunicationCampaignDto> UpdateAudienceAsync(Guid id, [FromQuery] Guid? academicYearId,
		[FromBody] LegacyCampaignDraftDto input)
	{
		var campaign = await appService.GetCampaignAsync(id, academicYearId);
		var update = LegacyCommunicationMapper.ToUpdateInput(campaign);
		update.AcademicYearId = academicYearId ?? campaign.AcademicYearId;
		update.AudienceDefinition = input.ToCampaignInput(campaign.AcademicMediumId, "Notification").AudienceDefinition;
		return await appService.UpdateCampaignAsync(id, update);
	}

	[HttpPut("{id}/channels")]
	public async Task<CommunicationCampaignDto> UpdateChannelsAsync(Guid id, [FromBody] LegacyChannelUpdateDto input, [FromQuery] Guid? academicYearId = null)
	{
		var campaign = await appService.GetCampaignAsync(id, academicYearId);
		var update = LegacyCommunicationMapper.ToUpdateInput(campaign);
		update.Channels = LegacyCommunicationMapper.ParseChannels(input.Channels);
		update.FallbackOrder = update.Channels;
		return await appService.UpdateCampaignAsync(id, update);
	}

	[HttpPut("{id}/message")]
	public async Task<CommunicationCampaignDto> ComposeMessageAndPublishAsync(Guid id, [FromBody] LegacyMessageUpdateDto input, [FromQuery] Guid? academicYearId = null)
	{
		var campaign = await appService.GetCampaignAsync(id, academicYearId);
		var update = LegacyCommunicationMapper.ToUpdateInput(campaign);
		update.PriorityId = input.PriorityId ?? campaign.PriorityId;
		update.Subject = input.Subject ?? input.SelectedTemplate?.Subject ?? campaign.Subject;
		update.Body = input.Message ?? input.SelectedTemplate?.Message ?? campaign.Body;
		update.TemplateId = input.SelectedTemplate?.ParsedId ?? campaign.TemplateId;

		await appService.UpdateCampaignAsync(id, update);
		return await appService.PublishCampaignAsync(id, academicYearId);
	}
}

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/notification-templates")]
public class NotificationTemplatesController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet]
	public Task<PagedResultDto<CommunicationTemplateDto>> GetListAsync([FromQuery] Guid? academicMediumId)
	{
		return appService.GetTemplatesAsync(new GetCommunicationTemplateListRequestDto
		{
			AcademicMediumId = academicMediumId,
			MaxResultCount = LimitedResultRequestDto.MaxMaxResultCount
		});
	}

	[HttpGet("{id}")]
	public Task<CommunicationTemplateDto> GetAsync(Guid id)
	{
		return appService.GetTemplateAsync(id);
	}

	[HttpPost]
	public Task<CommunicationTemplateDto> CreateAsync([FromQuery] Guid? academicMediumId, [FromBody] CreateUpdateCommunicationTemplateDto input)
	{
		input.AcademicMediumId = academicMediumId ?? input.AcademicMediumId;
		return appService.CreateTemplateAsync(input);
	}

	[HttpPut("{id}")]
	public Task<CommunicationTemplateDto> UpdateAsync(Guid id, [FromQuery] Guid? academicMediumId, [FromBody] CreateUpdateCommunicationTemplateDto input)
	{
		input.AcademicMediumId = academicMediumId ?? input.AcademicMediumId;
		return appService.UpdateTemplateAsync(id, input);
	}

	[HttpDelete("{id}")]
	public Task DeleteAsync(Guid id)
	{
		return appService.DeleteTemplateAsync(id);
	}
}

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/announcements")]
public class AnnouncementsController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet("dashboard")]
	public Task<AnnouncementDashboardDto> GetDashboardAsync([FromQuery] Guid academicYearId,
		[FromQuery] DateOnly? fromDate = null, [FromQuery] DateOnly? toDate = null)
		=> appService.GetAnnouncementDashboardAsync(academicYearId, fromDate, toDate);

	[HttpGet("{id}/deliveries")]
	public Task<AnnouncementDeliveryListResult> GetDeliveriesAsync(Guid id, [FromQuery] AnnouncementDeliveryListRequest input)
		=> appService.GetAnnouncementDeliveriesAsync(id, input);

	[HttpPost("{id}/deliveries/retry")]
	public Task<int> RetryDeliveriesAsync(Guid id, [FromQuery] Guid academicYearId, [FromBody] AnnouncementRetryRequest input)
		=> appService.RetryAnnouncementDeliveriesAsync(id, academicYearId, input);

	[HttpGet("worklist")]
	public Task<AnnouncementWorklistResult> GetWorklistAsync([FromQuery] AnnouncementWorklistRequest input)
	{
		return appService.GetAnnouncementWorklistAsync(input);
	}

	[HttpGet]
	public Task<PagedResultDto<CommunicationCampaignDto>> GetListAsync([FromQuery] LegacyCommunicationListRequest input)
	{
		return appService.GetCampaignsAsync(input.ToCampaignRequest("Announcement"));
	}

	[HttpPost]
	public Task<CommunicationCampaignDto> CreateAsync([FromQuery] Guid? academicMediumId, [FromQuery] Guid? academicYearId, [FromBody] LegacyCampaignDraftDto input)
	{
		return appService.CreateCampaignAsync(input.ToCampaignInput(academicMediumId, "Announcement", academicYearId));
	}

	[HttpPut]
	public async Task<CommunicationCampaignDto> UpdateAsync([FromQuery] Guid? academicMediumId, [FromQuery] Guid? academicYearId, [FromBody] LegacyCampaignDraftDto input)
	{
		if (!input.Id.HasValue)
		{
			throw new BusinessException("Communication:AnnouncementIdRequired");
		}

		if (academicYearId.HasValue && !academicMediumId.HasValue)
			academicMediumId = (await appService.GetCampaignAsync(input.Id.Value, academicYearId)).AcademicMediumId;

		return await appService.UpdateCampaignAsync(input.Id.Value, input.ToCampaignInput(academicMediumId, "Announcement", academicYearId));
	}

	[HttpGet("channel-options")]
	public Task<List<CommunicationOptionDto>> GetChannelsAsync([FromQuery] Guid academicYearId)
		=> appService.GetNotificationChannelOptionsAsync(academicYearId);

	[HttpPost("audience/preview")]
	public Task<AnnouncementComposePreviewDto> PreviewAudienceAsync([FromQuery] Guid academicYearId, [FromBody] AnnouncementComposePreviewInput input)
		=> appService.PreviewAnnouncementAsync(academicYearId, input);

	[HttpPost("formats/preview")]
	public Task<List<AnnouncementFormatPreviewDto>> PreviewFormatsAsync([FromQuery] Guid academicYearId, [FromBody] AnnouncementFormatPreviewInput input)
		=> appService.PreviewAnnouncementFormatsAsync(academicYearId, input);

	[HttpGet("{id:guid}")]
	public Task<CommunicationCampaignDto> GetAsync(Guid id, [FromQuery] Guid? academicYearId = null)
	{
		return appService.GetCampaignAsync(id, academicYearId);
	}

	[HttpDelete("{id:guid}")]
	public Task DeleteAsync(Guid id, [FromQuery] Guid? academicYearId = null)
	{
		return appService.DeleteCampaignAsync(id, academicYearId);
	}

	[HttpPut("{id:guid}/remove")]
	public async Task<IActionResult> RemoveAsync(Guid id, [FromQuery] Guid academicYearId, [FromBody] AnnouncementRemovalRequest input)
	{
		await appService.RemoveAnnouncementAsync(id, input.Reason, academicYearId);
		return NoContent();
	}

	[HttpPut("{id:guid}/publish")]
	public Task<CommunicationCampaignDto> PublishAsync(Guid id, [FromQuery] Guid? academicYearId = null,
		[FromQuery] bool publishNow = false)
		=> publishNow ? appService.PublishAnnouncementNowAsync(id, academicYearId) : appService.PublishCampaignAsync(id, academicYearId);

	[HttpPut("{id:guid}/schedule")]
	public Task<CommunicationCampaignDto> ScheduleAsync(Guid id, [FromQuery] Guid? academicYearId = null)
		=> appService.ScheduleAnnouncementAsync(id, academicYearId);
}

[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
public class CommunicationCompatibilityOptionsController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet("api/deliveryChannelTypeData")]
	public Task<List<CommunicationOptionDto>> GetDeliveryChannelTypeDataAsync()
	{
		return appService.GetChannelOptionsAsync();
	}

	[HttpGet("api/importanceLevelData")]
	public Task<List<CommunicationOptionDto>> GetImportanceLevelDataAsync()
	{
		return appService.GetImportanceLevelOptionsAsync();
	}

	[HttpGet("api/notificationHistoryData")]
	public Task<PagedResultDto<DeliveryAttemptDto>> GetNotificationHistoryDataAsync()
	{
		return appService.GetDeliveryAttemptsAsync(new GetDeliveryAttemptListRequestDto
		{
			MaxResultCount = LimitedResultRequestDto.MaxMaxResultCount
		});
	}

	[HttpGet("api/sentNotificationData")]
	public Task<PagedResultDto<CommunicationCampaignDto>> GetSentNotificationDataAsync([FromQuery] Guid? academicYearId)
	{
		return appService.GetCampaignsAsync(new GetCommunicationCampaignListRequestDto
		{
			CampaignType = "Notification",
			AcademicYearId = academicYearId,
			MaxResultCount = LimitedResultRequestDto.MaxMaxResultCount
		});
	}

	[HttpGet("api/classWiseAnnouncementData")]
	public Task<PagedResultDto<CommunicationCampaignDto>> GetClassWiseAnnouncementDataAsync([FromQuery] Guid? academicYearId)
	{
		return appService.GetCampaignsAsync(new GetCommunicationCampaignListRequestDto
		{
			CampaignType = "Announcement",
			AcademicYearId = academicYearId,
			MaxResultCount = LimitedResultRequestDto.MaxMaxResultCount
		});
	}

	[HttpGet("api/meetingData")]
	public Task<List<object>> GetMeetingDataAsync()
	{
		return Task.FromResult(new List<object>());
	}

	[HttpGet("api/meetingTypeData")]
	public Task<List<object>> GetMeetingTypeDataAsync()
	{
		return Task.FromResult(new List<object>());
	}

	[HttpGet("api/surveyTypeData")]
	public Task<List<object>> GetSurveyTypeDataAsync()
	{
		return Task.FromResult(new List<object>());
	}
}

public class LegacyCommunicationListRequest
{
	public Guid? AcademicYearId { get; set; }
	public Guid? AcademicMediumId { get; set; }
	public string? Search { get; set; }
	public string? Status { get; set; }
	public int? Page { get; set; }
	public int? PageSize { get; set; }

	public GetCommunicationCampaignListRequestDto ToCampaignRequest(string campaignType)
	{
		var pageSize = PageSize.GetValueOrDefault(10);
		var page = Math.Max(1, Page.GetValueOrDefault(1));

		var request = new GetCommunicationCampaignListRequestDto
		{
			AcademicMediumId = AcademicMediumId,
			AcademicYearId = AcademicYearId,
			CampaignType = campaignType,
			Search = Search,
			SkipCount = (page - 1) * pageSize,
			MaxResultCount = pageSize
		};

		if (!Status.IsNullOrWhiteSpace() && Enum.TryParse<CommunicationCampaignStatus>(Status, true, out var status))
		{
			request.Status = status;
		}

		return request;
	}
}

public record AnnouncementRemovalRequest([Required, StringLength(500)] string Reason);

public class LegacyCampaignDraftDto
{
	public Guid? Id { get; set; }
	public string? Title { get; set; }
	public string? Subject { get; set; }
	public string? Description { get; set; }
	public string? Body { get; set; }
	public string? Message { get; set; }
	public string? LanguageCode { get; set; }
	public DateTimeOffset? StartDate { get; set; }
	public DateTimeOffset? EndDate { get; set; }
	public string? AudienceMode { get; set; }
	public AnnouncementAutoAudienceDto? AutoGroup { get; set; }
	[MaxLength(4)]
	public List<AnnouncementChannelFormatDto>? ChannelFormats { get; set; }
	public List<CommunicationAttachmentDto> Attachments { get; set; } = [];
	public string? LinkUrl { get; set; }
	public Guid? TemplateId { get; set; }
	public bool RequiresAcknowledgement { get; set; }
	public List<string>? Channels { get; set; }
	public List<Guid> GroupIds { get; set; } = [];
	public List<Guid> StudentIds { get; set; } = [];
	public List<Guid> UserIds { get; set; } = [];
	public List<Guid> MemberIds { get; set; } = [];
	public List<LegacyMemberDto> Members { get; set; } = [];
	public LegacyTemplateDto? SelectedTemplate { get; set; }
	public List<LegacyAnnouncementTypeDto> Type { get; set; } = [];

	[JsonPropertyName("notification_preferences")]
	public List<string> NotificationPreferences { get; set; } = [];

	[JsonPropertyName("importance_level")]
	public object? ImportanceLevel { get; set; }
	public Guid? PriorityId { get; set; }

	public CreateUpdateCommunicationCampaignDto ToCampaignInput(Guid? academicMediumId, string campaignType, Guid? academicYearId = null)
	{
		var body = Body ?? Message ?? Description ?? SelectedTemplate?.Message ?? string.Empty;
		var isAnnouncement = campaignType == "Announcement";
		var mode = isAnnouncement ? AudienceMode : null;
		if (mode is not (null or "AutoGroup" or "CustomGroup"))
			throw new BusinessException("Communication:AnnouncementAudienceModeRequired");
		var channels = LegacyCommunicationMapper.ParseChannels(Channels is { Count: > 0 } ? Channels : NotificationPreferences);
		if (channels.Count == 0 && Channels == null && campaignType == "Announcement")
		{
			channels.Add(CommunicationChannelType.InApp);
		}

		return new CreateUpdateCommunicationCampaignDto
		{
			AcademicMediumId = academicMediumId,
			AcademicYearId = academicYearId,
			SourceModule = CommunicationSourceModule.Manual,
			CampaignType = campaignType,
			Title = campaignType == "Announcement"
				? Title ?? string.Empty : Title ?? Subject ?? SelectedTemplate?.TemplateName ?? $"{campaignType} draft",
			Subject = Subject ?? Title ?? SelectedTemplate?.Subject,
			Body = body,
			ImportanceLevel = ImportanceLevel is null or JsonElement { ValueKind: JsonValueKind.Null }
				? null : LegacyCommunicationMapper.ParseImportanceLevel(ImportanceLevel),
			PriorityId = PriorityId,
			TemplateId = isAnnouncement ? TemplateId ?? SelectedTemplate?.ParsedId : SelectedTemplate?.ParsedId,
			ChannelFormats = isAnnouncement ? ChannelFormats : null,
			Attachments = isAnnouncement ? Attachments : [],
			LinkUrl = isAnnouncement ? LinkUrl : null,
			AnnouncementTypeId = Type.FirstOrDefault(x => x.Id.HasValue)?.Id,
			AudienceDefinition = new CommunicationAudienceDefinitionDto
			{
				AnnouncementAudienceMode = mode,
				AutoGroup = mode == "AutoGroup" ? AutoGroup ?? new() : null,
				GroupIds = mode == "AutoGroup" ? [] : GroupIds,
				StudentIds = mode == null ? StudentIds : [],
				UserIds = mode == null ? UserIds.Concat(MemberIds).Distinct().ToList() : [],
				ExplicitRecipients = mode == null ? Members.Select(x => x.ToRecipient()).ToList() : [],
				ParentsFirst = true
			},
			Channels = channels,
			FallbackOrder = channels,
			LanguageCode = LanguageCode ?? "en",
			ScheduledAt = StartDate,
			DueAt = campaignType == "Announcement" ? EndDate : null,
			RequiresAcknowledgement = campaignType == "Announcement" && RequiresAcknowledgement
		};
	}
}

public class LegacyMemberDto
{
	public Guid? Id { get; set; }
	public string? Name { get; set; }
	public string? Email { get; set; }
	public string? ContactNumber { get; set; }
	public string? MobileNumber { get; set; }
	public string? Type { get; set; }

	public CommunicationExplicitRecipientDto ToRecipient()
	{
		return new CommunicationExplicitRecipientDto
		{
			RecipientType = Type ?? "ParentGuardian",
			RecipientId = Id,
			DisplayName = Name ?? Email ?? ContactNumber ?? MobileNumber ?? "Recipient",
			Email = Email,
			MobileNumber = MobileNumber ?? ContactNumber,
			IsParentDefault = string.Equals(Type, "student", StringComparison.OrdinalIgnoreCase) == false
		};
	}
}

public class LegacyTemplateDto
{
	public string? Id { get; set; }
	public string? TemplateName { get; set; }
	public string? Subject { get; set; }
	public string? Message { get; set; }
	public Guid? ParsedId => Guid.TryParse(Id, out var id) ? id : null;
}

public class LegacyAnnouncementTypeDto
{
	public Guid? Id { get; set; }
	public string? AnnouncementType { get; set; }
}

public class LegacyChannelUpdateDto
{
	public List<string> Channels { get; set; } = [];
}

public class LegacyMessageUpdateDto
{
	public Guid? PriorityId { get; set; }
	public string? Subject { get; set; }
	public string? Message { get; set; }
	public LegacyTemplateDto? SelectedTemplate { get; set; }
}

public static class LegacyCommunicationMapper
{
	public static CreateUpdateCommunicationCampaignDto ToUpdateInput(CommunicationCampaignDto campaign)
	{
		return new CreateUpdateCommunicationCampaignDto
		{
			AcademicMediumId = campaign.AcademicMediumId,
			AcademicYearId = campaign.AcademicYearId,
			SourceModule = campaign.SourceModule,
			SourceEntityType = campaign.SourceEntityType,
			SourceEntityId = campaign.SourceEntityId,
			SourceReference = campaign.SourceReference,
			CampaignType = campaign.CampaignType,
			Title = campaign.Title,
			Subject = campaign.Subject,
			Body = campaign.Body,
			ImportanceLevel = campaign.ImportanceLevel,
			PriorityId = campaign.PriorityId,
			ApprovalRequired = campaign.ApprovalRequired,
			TemplateId = campaign.TemplateId,
			AnnouncementTypeId = campaign.AnnouncementTypeId,
			AudienceDefinition = campaign.AudienceDefinition,
			Channels = campaign.Channels,
			FallbackOrder = campaign.FallbackOrder,
			Attachments = campaign.Attachments,
			LinkUrl = campaign.LinkUrl,
			LanguageCode = campaign.LanguageCode,
			ScheduledAt = campaign.ScheduledAt,
			DueAt = campaign.DueAt,
			RequiresAcknowledgement = campaign.RequiresAcknowledgement
		};
	}

	public static List<CommunicationChannelType> ParseChannels(IEnumerable<string>? channels)
	{
		return (channels ?? [])
			.Select(ParseChannel)
			.Where(x => x.HasValue)
			.Select(x => x!.Value)
			.Distinct()
			.ToList();
	}

	public static string ToChannelLabel(CommunicationChannelType channel)
	{
		return channel switch
		{
			CommunicationChannelType.WhatsApp => "WhatsApp",
			CommunicationChannelType.Sms => "SMS",
			CommunicationChannelType.Email => "Email",
			CommunicationChannelType.InApp => "In-App",
			_ => channel.ToString()
		};
	}

	public static CommunicationImportanceLevel ParseImportanceLevel(object? value)
	{
		var normalized = value switch
		{
			null => null,
			string text => text,
			JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
			JsonElement { ValueKind: JsonValueKind.Object } element when element.TryGetProperty("levelName", out var levelName) => levelName.GetString(),
			JsonElement { ValueKind: JsonValueKind.Object } element when element.TryGetProperty("name", out var name) => name.GetString(),
			_ => value.ToString()
		};

		if (normalized.IsNullOrWhiteSpace())
		{
			return CommunicationImportanceLevel.Normal;
		}

		return normalized.Trim().ToLowerInvariant() switch
		{
			"urgent" or "high" => CommunicationImportanceLevel.Urgent,
			"critical" => CommunicationImportanceLevel.Critical,
			_ => CommunicationImportanceLevel.Normal
		};
	}

	private static CommunicationChannelType? ParseChannel(string? channel)
	{
		if (channel.IsNullOrWhiteSpace())
		{
			return null;
		}

		return channel.Trim().Replace("-", string.Empty).Replace(" ", string.Empty).ToLowerInvariant() switch
		{
			"whatsapp" => CommunicationChannelType.WhatsApp,
			"sms" => CommunicationChannelType.Sms,
			"email" => CommunicationChannelType.Email,
			"inapp" or "push" or "pushnotification" or "app" => CommunicationChannelType.InApp,
			_ => null
		};
	}
}
