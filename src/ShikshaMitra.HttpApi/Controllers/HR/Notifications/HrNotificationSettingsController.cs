using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.Notifications;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Notification;

namespace ShikshaMitra.Controllers.HR.Notifications;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/hr/notifications/events")]
[Authorize(Permission.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class HrNotificationSettingsController(IHrNotificationSettingsAppService settings) : AbpControllerBase
{
	[HttpGet]
	public Task<HrNotificationSettingsDto> GetAsync(CancellationToken cancellationToken) => settings.GetAsync(cancellationToken);

	[HttpPut]
	[Authorize(Permission.Add)]
	public Task<HrNotificationSettingsDto> SaveChangesAsync([FromBody] SaveHrNotificationSettingsDto input,
		CancellationToken cancellationToken) => settings.SaveChangesAsync(input, cancellationToken);

	[HttpPut("{eventKey}")]
	[Authorize(Permission.Add)]
	public Task<HrNotificationEventSettingDto> SaveAsync(string eventKey, [FromBody] SaveHrNotificationEventSettingDto input,
		CancellationToken cancellationToken) => settings.SaveAsync(eventKey, input, cancellationToken);
}
