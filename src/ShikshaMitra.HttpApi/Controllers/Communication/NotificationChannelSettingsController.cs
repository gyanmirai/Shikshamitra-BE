using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Communication;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Communication;

[Authorize]
[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/settings/notification-channels")]
[Route("api/communication/settings/announcement-channels")]
public class NotificationChannelSettingsController(ICommunicationAppService appService) : AbpControllerBase
{
	[HttpGet]
	public Task<int[]> GetAsync() => appService.GetNotificationChannelSettingsAsync();

	[HttpGet("options")]
	public Task<List<CommunicationOptionDto>> GetOptionsAsync([FromQuery] Guid academicYearId) =>
		appService.GetNotificationChannelOptionsAsync(academicYearId);

	[HttpPut]
	public Task<int[]> UpdateAsync([FromBody] CommunicationChannelType[] channels) =>
		appService.UpdateNotificationChannelSettingsAsync(channels);
}
