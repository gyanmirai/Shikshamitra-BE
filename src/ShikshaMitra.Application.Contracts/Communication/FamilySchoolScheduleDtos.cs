using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Communication;

public sealed record FamilySchoolScheduleItem(Guid Id, string OccurrenceKey, string Title, string Kind,
	string? CategoryName, DateTimeOffset StartAt, DateTimeOffset EndAt, string? Location, string? Description,
	string Status, string? Response, bool CanRespond, bool AllDay, string TimeZone, string ResponseMode,
	string? Agenda, string? Programme, string? JoinLink, string? OrganizerName,
	List<FamilySchoolScheduleAttachment> Attachments, string? Resources, string LocalStartAt, string LocalEndAt);

public sealed record FamilySchoolScheduleAttachment(Guid Id, string Name, string ContentType, long Size);

public sealed record FamilySchoolScheduleList(List<FamilySchoolScheduleItem> Items);
public sealed record FamilySchoolSchedulePage(List<FamilySchoolScheduleItem> Items, int Page, int PageSize, int TotalCount);

public sealed record FamilySchoolScheduleResponse(Guid StudentId, string OccurrenceKey, string Response);

public interface IFamilySchoolScheduleAppService : IApplicationService
{
	Task<FamilySchoolScheduleList> GetListAsync(Guid studentId, DateOnly from, DateOnly to);
	Task<FamilySchoolSchedulePage> GetPastAsync(Guid studentId, DateOnly before, int page, int pageSize);
	Task<FamilySchoolScheduleItem> GetAsync(Guid id, Guid studentId, string occurrenceKey);
	Task<FamilySchoolScheduleItem> RespondAsync(Guid id, FamilySchoolScheduleResponse input);
	Task<(SchoolScheduleAttachment Attachment, Stream Content)> DownloadAsync(Guid id, Guid attachmentId, Guid studentId, string occurrenceKey);
}
