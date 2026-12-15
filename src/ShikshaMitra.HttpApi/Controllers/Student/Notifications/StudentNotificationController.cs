using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Controllers.Student.Notifications;

[Authorize, DisableAuditing, Area("app"), RemoteService(Name = "ShikshaMitra")]
[Route("api/student/notifications")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class StudentNotificationController : AbpControllerBase
{
	private const string View = ShikshaMitraSubmodulePermissions.Students.Notification_AttendanceManagement.View;
	private const string Add = ShikshaMitraSubmodulePermissions.Students.Notification_AttendanceManagement.Add;

	[HttpGet("catalogue"), Authorize(View)]
	public Task<StudentNotificationCatalogueDto> GetCatalogueAsync([FromServices] IStudentNotificationRuleAppService rules,
		CancellationToken cancellationToken) => rules.GetCatalogueAsync(cancellationToken);

	[HttpGet("rules"), Authorize(View)]
	public Task<PagedResultDto<AcademicNotificationRuleListItemDto>> GetRulesAsync([FromQuery] GetAcademicNotificationRulesDto input,
		[FromServices] IStudentNotificationRuleAppService rules, CancellationToken cancellationToken) => rules.GetRulesAsync(input, cancellationToken);

	[HttpPut("rules/{eventKey}"), Authorize(Add)]
	public Task<AcademicNotificationRuleDto> SaveRuleAsync(string eventKey, [FromBody] SaveAcademicNotificationRuleDto input,
		[FromServices] IStudentNotificationRuleAppService rules, CancellationToken cancellationToken) => rules.SaveRuleAsync(eventKey, input, cancellationToken);

	[HttpGet("history/recent"), Authorize(View)]
	public Task<AcademicNotificationRecentDeliveriesDto> GetRecentAsync([FromQuery] string? eventKey, [FromQuery] string? cursor,
		[FromServices] IStudentNotificationHistoryAppService history, CancellationToken cancellationToken) =>
		history.GetRecentAsync(eventKey, cursor, cancellationToken);

	[HttpGet("operations/{id:guid}"), Authorize(View)]
	public Task<AcademicNotificationOperationStatusDto> GetOperationAsync(Guid id,
		[FromServices] IStudentNotificationHistoryAppService history, CancellationToken cancellationToken) => history.GetOperationAsync(id, cancellationToken);

	[HttpGet("history"), Authorize(View)]
	public Task<PagedResultDto<AcademicNotificationHistoryItemDto>> GetHistoryAsync([FromQuery] GetAcademicNotificationHistoryDto input,
		[FromServices] IStudentNotificationHistoryAppService history, CancellationToken cancellationToken) => history.GetHistoryAsync(input, cancellationToken);
}
