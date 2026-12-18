using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport.Notification;

namespace ShikshaMitra.Controllers.Transport;

[Authorize(Permissions.View), Area("app"), RemoteService(Name = "ShikshaMitra")]
[Route("api/transport/notifications/templates")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class TransportNotificationTemplateController(INotificationTemplateAppService templates) : AbpControllerBase
{
	private const CommunicationSourceModule Module = CommunicationSourceModule.Transport;

	[HttpGet]
	public Task<PagedResultDto<NotificationTemplateDto>> GetListAsync([FromQuery] GetNotificationTemplateListInput input,
		CancellationToken cancellationToken)
	{
		NotificationTemplateEventModule.Ensure(input.EventKey, Module);
		return templates.GetListAsync(input, cancellationToken);
	}

	[HttpGet("options")]
	public Task<PagedResultDto<PublishedNotificationTemplateOptionDto>> GetOptionsAsync([FromQuery] GetNotificationTemplateListInput input,
		CancellationToken cancellationToken)
	{
		NotificationTemplateEventModule.Ensure(input.EventKey, Module);
		return templates.GetPublishedOptionsAsync(input, cancellationToken);
	}

	[HttpGet("{id:guid}/history")]
	public async Task<IReadOnlyList<NotificationTemplateDto>> GetHistoryAsync(Guid id, CancellationToken cancellationToken)
	{
		await templates.EnsureTemplateModuleAsync(id, Module, null, cancellationToken);
		return await templates.GetHistoryAsync(id, cancellationToken);
	}

	[HttpPost("preview"), Authorize(Permissions.Add)]
	public Task<NotificationTemplatePreviewDto> PreviewAsync([FromBody] PreviewNotificationTemplateDraftDto input,
		CancellationToken cancellationToken)
	{
		NotificationTemplateEventModule.Ensure(input.EventKey, Module);
		return templates.PreviewDraftAsync(input, cancellationToken);
	}

	[HttpPost("initialize-defaults"), Authorize(Permissions.Add)]
	public Task<int> InitializeDefaultsAsync([FromBody] InitializeAcademicNotificationDefaultsDto input, CancellationToken cancellationToken)
	{
		NotificationTemplateEventModule.Ensure(input.EventKey, Module);
		return templates.InitializeDefaultsAsync(input.EventKey, cancellationToken);
	}

	[HttpPost, Authorize(Permissions.Add)]
	public async Task<NotificationTemplateDto> CreateAsync([FromBody] CreateNotificationTemplateDto input, CancellationToken cancellationToken)
	{
		NotificationTemplateEventModule.Ensure(input.EventKey, Module);
		if (input.ExistingTemplateId is Guid id) await templates.EnsureTemplateModuleAsync(id, Module, null, cancellationToken);
		return await templates.CreateAsync(input, cancellationToken);
	}

	[HttpPut("{id:guid}/draft"), Authorize(Permissions.Add)]
	public async Task<NotificationTemplateDto> SaveDraftAsync(Guid id, [FromBody] UpdateNotificationTemplateDraftDto input,
		CancellationToken cancellationToken)
	{
		await templates.EnsureTemplateModuleAsync(id, Module, input.RevisionId, cancellationToken);
		return await templates.UpdateDraftAsync(id, input, cancellationToken);
	}

	[HttpPost("{id:guid}/publish"), Authorize(Permissions.Add)]
	public async Task<NotificationTemplateDto> PublishAsync(Guid id, [FromBody] NotificationTemplateRevisionCommandDto input,
		CancellationToken cancellationToken)
	{
		await templates.EnsureTemplateModuleAsync(id, Module, input.RevisionId, cancellationToken);
		return await templates.PublishAsync(id, input, cancellationToken);
	}

	[HttpDelete("{id:guid}/draft"), Authorize(Permissions.Delete)]
	public async Task DeleteDraftAsync(Guid id, [FromBody] NotificationTemplateRevisionCommandDto input, CancellationToken cancellationToken)
	{
		await templates.EnsureTemplateModuleAsync(id, Module, input.RevisionId, cancellationToken);
		await templates.DeleteDraftAsync(id, input, cancellationToken);
	}
}
