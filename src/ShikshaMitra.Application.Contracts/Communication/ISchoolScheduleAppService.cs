using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace ShikshaMitra.Communication;

public record SchoolScheduleCategoryDto(Guid Id, string Name, bool IsDefault);

public interface ISchoolScheduleAppService : IApplicationService
{
	Task<bool> CanManageAsync(Guid academicYearId);
	Task<List<SchoolScheduleCategoryDto>> GetCategoriesAsync(Guid academicYearId, string kind);
	Task<List<CommunicationGroupAudienceDto>> FindStaffAsync(Guid academicYearId, string? search);
	Task<SchoolScheduleWorkspaceResult> GetListAsync(Guid academicYearId, int skipCount = 0, int maxResultCount = 10,
		string? status = null, string? search = null, string? sort = null, bool descending = false,
		AcademicAudienceFilter? academicScope = null, string? columnFilters = null);
	Task<List<SchoolScheduleCalendarItem>> GetCalendarAsync(Guid academicYearId, DateTimeOffset from, DateTimeOffset to,
		string? status = null, AcademicAudienceFilter? academicScope = null);
	Task<List<SchoolScheduleRoom>> GetRoomsAsync(Guid academicYearId, DateTime localDate);
	Task<List<SchoolScheduleSuggestion>> SuggestAsync(SchoolScheduleInput input);
	Task<SchoolScheduleDetail> GetAsync(Guid id, string? occurrenceKey = null);
	Task<SchoolScheduleDeliverySummary> GetDeliverySummaryAsync(Guid id);
	Task<SchoolScheduleDeliveryList> GetDeliveriesAsync(Guid id, Guid academicYearId, string? occurrenceKey, string status,
		string? search = null, int skipCount = 0, int maxResultCount = 10);
	Task<int> RetryDeliveriesAsync(Guid id, SchoolScheduleDeliveryRetry input);
	Task<SchoolSchedulePreview> PreviewAsync(SchoolScheduleInput input);
	Task<SchoolScheduleDetail> SaveAsync(SchoolScheduleSave input);
	Task CancelAsync(Guid id, SchoolScheduleCancel input);
	Task RespondAsync(Guid id, SchoolScheduleResponse input);
	Task SetResourcesAsync(Guid id, SchoolScheduleResources input);
	Task<SchoolScheduleAttachment> UploadAsync(Guid id, Guid academicYearId, IRemoteStreamContent file);
	Task<(SchoolScheduleAttachment Attachment, Stream Content)> DownloadAsync(Guid id, Guid attachmentId, string? occurrenceKey);
}
