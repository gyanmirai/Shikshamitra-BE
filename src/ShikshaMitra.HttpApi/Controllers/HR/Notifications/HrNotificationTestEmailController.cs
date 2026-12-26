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
[Route("api/hr/notifications/test-email")]
[Authorize(Permission.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class HrNotificationTestEmailController(IHrNotificationTestEmailAppService email) : AbpControllerBase
{
	[HttpPost]
	[Authorize(Permission.Add)]
	public Task<HrTestEmailResult> SendAsync([FromBody] HrTestEmailInput input, CancellationToken cancellationToken) =>
		email.SendAsync(input, cancellationToken);
}
