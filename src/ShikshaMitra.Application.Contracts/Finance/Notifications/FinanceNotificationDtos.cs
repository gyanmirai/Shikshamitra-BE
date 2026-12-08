using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Notifications;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Finance.Notifications;

public interface IFinanceNotificationRuleAppService : IApplicationService
{
	Task<StudentNotificationCatalogueDto> GetCatalogueAsync(CancellationToken cancellationToken);
	Task<PagedResultDto<AcademicNotificationRuleListItemDto>> GetRulesAsync(GetAcademicNotificationRulesDto input,
		CancellationToken cancellationToken);
	Task<AcademicNotificationRuleDto> SaveRuleAsync(string eventKey, SaveFinanceNotificationRuleDto input,
		CancellationToken cancellationToken);
	Task<PagedResultDto<FinanceNotificationStaffOption>> GetStaffAsync(string eventKey, string? search, Guid[]? selected,
		int skipCount, CancellationToken cancellationToken);
}

public interface IFinanceNotificationHistoryAppService : IApplicationService
{
	Task<PagedResultDto<FinanceNotificationHistoryItemDto>> GetHistoryAsync(FinanceNotificationHistoryQuery input,
		CancellationToken cancellationToken);
}

public sealed record SaveFinanceNotificationRuleDto(AcademicNotificationScopeDto Scope, bool Enabled,
	Guid? TemplateId, string? ConcurrencyStamp, IReadOnlyList<Guid>? StaffUserIds = null);

public sealed record FinanceNotificationStaffOption(Guid UserId, string Name);

public sealed class FinanceNotificationHistoryQuery : PagedResultRequestDto
{
	public Guid AcademicYearId { get; set; }
	public string? EventKey { get; set; }
	public DateTimeOffset? From { get; set; }
	public DateTimeOffset? To { get; set; }
	public NotificationDispatchState? Status { get; set; }
}

public sealed record FinanceNotificationHistoryItemDto(Guid OperationId, string EventKey, DateTimeOffset OccurredAt,
	NotificationIntentState IntentStatus, NotificationDispatchState? DeliveryStatus, int? Attempt, string? Reason);
