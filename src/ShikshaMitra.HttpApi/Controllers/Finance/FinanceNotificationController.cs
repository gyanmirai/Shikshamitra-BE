using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Finance.Notifications;
using ShikshaMitra.Students.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Notification;

namespace ShikshaMitra.Controllers.Finance;

[Authorize(Permissions.View), Area("app"), RemoteService(Name = "ShikshaMitra")]
[Route("api/finance/notifications")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class FinanceNotificationController(IFinanceNotificationRuleAppService rules, IFinanceNotificationHistoryAppService history) : AbpControllerBase
{
	[HttpGet("catalogue")]
	public Task<StudentNotificationCatalogueDto> GetCatalogueAsync(CancellationToken cancellationToken) =>
		rules.GetCatalogueAsync(cancellationToken);

	[HttpGet("rules")]
	public Task<PagedResultDto<AcademicNotificationRuleListItemDto>> GetRulesAsync([FromQuery] GetAcademicNotificationRulesDto input,
		CancellationToken cancellationToken) => rules.GetRulesAsync(input, cancellationToken);

	[HttpPut("rules/{eventKey}"), Authorize(Permissions.Add)]
	public Task<AcademicNotificationRuleDto> SaveRuleAsync(string eventKey, [FromBody] SaveFinanceNotificationRuleDto input,
		CancellationToken cancellationToken) => rules.SaveRuleAsync(eventKey, input, cancellationToken);

	[HttpGet("rules/{eventKey}/staff"), Authorize(Permissions.Add)]
	public Task<PagedResultDto<FinanceNotificationStaffOption>> GetStaffAsync(string eventKey, [FromQuery] string? search,
		[FromQuery] Guid[]? selected, [FromQuery] int skipCount, CancellationToken cancellationToken) =>
		rules.GetStaffAsync(eventKey, search, selected, skipCount, cancellationToken);

	[HttpGet("history")]
	public Task<PagedResultDto<FinanceNotificationHistoryItemDto>> GetHistoryAsync([FromQuery] FinanceNotificationHistoryQuery input,
		CancellationToken cancellationToken) => history.GetHistoryAsync(input, cancellationToken);
}
