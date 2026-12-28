using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Notifications;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Transport.Notifications;

public interface ITransportNotificationRuleAppService : IApplicationService
{
	Task<StudentNotificationCatalogueDto> GetCatalogueAsync(CancellationToken cancellationToken);
	Task<PagedResultDto<AcademicNotificationRuleListItemDto>> GetRulesAsync(GetAcademicNotificationRulesDto input,
		CancellationToken cancellationToken);
	Task<AcademicNotificationRuleDto> SaveRuleAsync(string eventKey, SaveTransportNotificationRuleDto input,
		CancellationToken cancellationToken);

}

public interface ITransportNotificationHistoryAppService : IApplicationService
{
	Task<PagedResultDto<TransportNotificationHistoryItemDto>> GetHistoryAsync(TransportNotificationHistoryQuery input,
		CancellationToken cancellationToken);
}

public sealed record SaveTransportNotificationRuleDto(AcademicNotificationScopeDto Scope, bool Enabled,
	Guid? TemplateId, string? ConcurrencyStamp, bool IncludeStudentAccount = false, Guid? StudentTemplateId = null);

public sealed class TransportNotificationHistoryQuery : PagedResultRequestDto
{
	public Guid AcademicYearId { get; set; }
	public string? EventKey { get; set; }
	public DateTimeOffset? From { get; set; }
	public DateTimeOffset? To { get; set; }
	public NotificationDispatchState? Status { get; set; }
}

public sealed record TransportNotificationHistoryItemDto(Guid OperationId, string EventKey, DateTimeOffset OccurredAt,
	NotificationIntentState IntentStatus, NotificationDispatchState? DeliveryStatus, int? Attempt, string? Reason);
