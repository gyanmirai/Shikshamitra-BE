using System;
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
[Route("api/hr/notifications/deliveries")]
[Authorize(Permission.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class HrDeliveryController(IHrDeliveryAppService deliveries) : AbpControllerBase
{
	[HttpGet]
	public Task<HrDeliveryPage> GetAsync([FromQuery] HrDeliveryQuery input, CancellationToken cancellationToken) =>
		deliveries.GetAsync(input, cancellationToken);

	[HttpPost("{id:guid}/retry")]
	[Authorize(Permission.Add)]
	public Task RetryAsync(Guid id, [FromBody] HrDeliveryRetry input, CancellationToken cancellationToken) =>
		deliveries.RetryAsync(id, input, cancellationToken);
}
