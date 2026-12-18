using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Transport.Notifications;
using ShikshaMitra.Students.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport.Notification;

namespace ShikshaMitra.Controllers.Transport;

[Authorize(Permissions.View), Area("app"), RemoteService(Name = "ShikshaMitra")]
[Route("api/transport/notifications")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class TransportNotificationController(ITransportNotificationRuleAppService rules, ITransportNotificationHistoryAppService history) : AbpControllerBase
{
	[HttpGet("catalogue")]
	public Task<StudentNotificationCatalogueDto> GetCatalogueAsync(CancellationToken cancellationToken) =>
		rules.GetCatalogueAsync(cancellationToken);

	[HttpGet("rules")]
	public Task<PagedResultDto<AcademicNotificationRuleListItemDto>> GetRulesAsync([FromQuery] GetAcademicNotificationRulesDto input,
		CancellationToken cancellationToken) => rules.GetRulesAsync(input, cancellationToken);

	[HttpPut("rules/{eventKey}"), Authorize(Permissions.Add)]
	public Task<AcademicNotificationRuleDto> SaveRuleAsync(string eventKey, [FromBody] SaveTransportNotificationRuleDto input,
		CancellationToken cancellationToken) => rules.SaveRuleAsync(eventKey, input, cancellationToken);

	[HttpGet("history")]
	public Task<PagedResultDto<TransportNotificationHistoryItemDto>> GetHistoryAsync([FromQuery] TransportNotificationHistoryQuery input,
		CancellationToken cancellationToken) => history.GetHistoryAsync(input, cancellationToken);
}
