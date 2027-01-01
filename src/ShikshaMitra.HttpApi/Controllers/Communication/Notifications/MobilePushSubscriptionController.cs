using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Controllers.Communication.Notifications;

[Authorize, DisableAuditing, Area("app"), RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/notifications/me/mobile-push/subscriptions")]
public class MobilePushSubscriptionController(IMobilePushSubscriptionAppService subscriptions) : AbpControllerBase
{
	[HttpPost]
	public Task<MobilePushSubscriptionDto> RegisterAsync([FromBody] RegisterMobilePushSubscriptionDto input, CancellationToken cancellationToken) =>
		subscriptions.RegisterAsync(input, cancellationToken);

	[HttpDelete("{installationId:guid}")]
	public Task DisableAsync(Guid installationId, CancellationToken cancellationToken) =>
		subscriptions.DisableAsync(installationId, cancellationToken);
}
