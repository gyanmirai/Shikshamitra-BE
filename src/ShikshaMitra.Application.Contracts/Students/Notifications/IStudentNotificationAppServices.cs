using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.Notifications;

public sealed record StudentNotificationCatalogueDto(IReadOnlyList<AcademicNotificationCatalogueEventDto> Events,
	IReadOnlyList<AcademicNotificationChannelDto> Channels, bool CanAccessWholeSchoolScope)
{
	public bool IsQueueWorkerEnabled { get; init; }
	public bool IsSchoolQueuePaused { get; init; }
	public IReadOnlyList<CommunicationChannelType> PausedChannels { get; init; } = [];
}

public interface IStudentNotificationRuleAppService : IApplicationService
{
	Task<StudentNotificationCatalogueDto> GetCatalogueAsync(CancellationToken cancellationToken = default);
	Task<PagedResultDto<AcademicNotificationRuleListItemDto>> GetRulesAsync(GetAcademicNotificationRulesDto input,
		CancellationToken cancellationToken = default);
	Task<AcademicNotificationRuleDto> SaveRuleAsync(string eventKey, SaveAcademicNotificationRuleDto input,
		CancellationToken cancellationToken = default);
}

public interface IStudentNotificationHistoryAppService : IApplicationService
{
	Task<AcademicNotificationRecentDeliveriesDto> GetRecentAsync(string? eventKey, string? cursor,
		CancellationToken cancellationToken = default);
	Task<AcademicNotificationOperationStatusDto> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
	Task<PagedResultDto<AcademicNotificationHistoryItemDto>> GetHistoryAsync(GetAcademicNotificationHistoryDto input,
		CancellationToken cancellationToken = default);
}
