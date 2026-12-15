using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Students.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Uow;

namespace ShikshaMitra.Communication.Notifications;

[Authorize, RemoteService(false), DisableAuditing]
public class NotificationTemplateAppService(NotificationTemplateRevisionService revisions, NotificationTemplatePreviewService previews,
	AcademicNotificationStaffAudit audit, StudentNotificationStaffAudit studentAudit)
	: ApplicationService, INotificationTemplateAppService
{
	public virtual Task EnsureTemplateModuleAsync(Guid templateId, CommunicationSourceModule module, Guid? revisionId,
		CancellationToken cancellationToken = default) => revisions.EnsureTemplateModuleAsync(templateId, module, revisionId, cancellationToken);

	public virtual Task<int> InitializeDefaultsAsync(string eventKey, CancellationToken cancellationToken = default) => revisions.InitializeDefaultsAsync(eventKey, cancellationToken);
	public virtual Task<NotificationTemplateDto> GetAsync(Guid templateId, CancellationToken cancellationToken = default) => revisions.GetAsync(templateId, cancellationToken);
	public virtual Task<IReadOnlyList<NotificationTemplateDto>> GetHistoryAsync(Guid templateId, CancellationToken cancellationToken = default) => revisions.GetHistoryAsync(templateId, cancellationToken);
	public virtual Task<PagedResultDto<NotificationTemplateDto>> GetListAsync(GetNotificationTemplateListInput input, CancellationToken cancellationToken = default) => revisions.GetListAsync(input, cancellationToken);
	public virtual Task<PagedResultDto<PublishedNotificationTemplateOptionDto>> GetPublishedOptionsAsync(GetNotificationTemplateListInput input,
		CancellationToken cancellationToken = default) => revisions.GetPublishedOptionsAsync(input, cancellationToken);
	public virtual Task<NotificationTemplateDto> CreateAsync(CreateNotificationTemplateDto input, CancellationToken cancellationToken = default) => revisions.CreateAsync(input, cancellationToken);
	public virtual Task<NotificationTemplateDto> UpdateDraftAsync(Guid templateId, UpdateNotificationTemplateDraftDto input, CancellationToken cancellationToken = default) => revisions.UpdateDraftAsync(templateId, input, cancellationToken);
	[UnitOfWork(true)]
	public virtual async Task<NotificationTemplateDto> PublishAsync(Guid templateId, NotificationTemplateRevisionCommandDto input, CancellationToken cancellationToken = default)
	{
		var published = await revisions.PublishAsync(templateId, input, cancellationToken);
		if (CurrentTenant.Id is Guid tenantId && published.PublishedByUserId is Guid actorId)
		{
			if (NotificationTemplateEventModule.Contains(published.EventKey, CommunicationSourceModule.Academic))
				await audit.WriteTemplateAsync(tenantId, actorId, published, cancellationToken);
			else if (NotificationTemplateEventModule.Contains(published.EventKey, CommunicationSourceModule.Student))
				await studentAudit.WriteTemplateAsync(tenantId, actorId, published, cancellationToken);
		}
		return published;
	}
	public virtual Task<NotificationTemplateDto> RestoreDefaultAsync(Guid templateId, RestoreNotificationTemplateDto input, CancellationToken cancellationToken = default) => revisions.RestoreDefaultAsync(templateId, input.HeaderConcurrencyStamp, cancellationToken);
	public virtual Task RetireAsync(Guid templateId, NotificationTemplateRevisionCommandDto input, CancellationToken cancellationToken = default) => revisions.RetireAsync(templateId, input, cancellationToken);
	public virtual Task DeleteDraftAsync(Guid templateId, NotificationTemplateRevisionCommandDto input, CancellationToken cancellationToken = default) => revisions.DeleteDraftAsync(templateId, input, cancellationToken);
	public virtual Task<NotificationTemplatePreviewDto> PreviewAsync(Guid templateId, Guid revisionId, CancellationToken cancellationToken = default) => previews.PreviewAsync(templateId, revisionId, cancellationToken);
	[UnitOfWork(false)]
	public virtual async Task<NotificationTemplatePreviewDto> PreviewDraftAsync(PreviewNotificationTemplateDraftDto input,
		CancellationToken cancellationToken = default) =>
		previews.RenderExample(await revisions.BuildDraftPreviewAsync(input, cancellationToken));
}
