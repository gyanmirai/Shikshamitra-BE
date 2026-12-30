using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace ShikshaMitra.Academic.Mobile;

public record LectureNoteMaterialDto(Guid Id, string Name, string Type, string ContentType, long Size, string? Caption);
public record MobileLectureNoteRow(Guid Id, string Title, DateOnly Date, string? Chapter, int MaterialCount);
public record MobileLectureNoteByDateRow(Guid PeriodId, int? PeriodNumber, DateTimeOffset StartDateTime, Guid SubjectId, string SubjectName, Guid? DiaryId, string? DiaryStatus, string? Title, DateOnly Date, string? Chapter, int MaterialCount, bool HasContent, string? TeacherName = null);
public record MobileLectureNoteDetail(Guid Id, string Title, DateOnly Date, string? Chapter, string Summary, IReadOnlyList<LectureNoteMaterialDto> Materials, string? TeacherName = null);
public record DiaryLectureNoteState(IReadOnlyList<LectureNoteMaterialDto> Evidence, IReadOnlyList<Guid> SharedIds, DateTime? PublishedAt);

public sealed class ShareLectureNoteInput
{
    [Required, MaxLength(20)]
    public List<Guid> EvidenceIds { get; set; } = [];
}

public interface IMobileLectureNoteAppService : IApplicationService
{
    Task<MobilePage<MobileLectureNoteRow>> GetListAsync(Guid subjectId, MobileListInput input);
    Task<MobilePage<MobileLectureNoteByDateRow>> GetListByDateAsync(MobileListInput input);
    Task<MobileLectureNoteDetail> GetAsync(Guid id, MobileAcademicInput input);
    Task<MobileFileDto> GetFileAsync(Guid id, Guid materialId, MobileAcademicInput input, bool thumbnail = false);
}

public interface IDiaryLectureNoteAppService : IApplicationService
{
    Task<DiaryLectureNoteState> GetAsync(Guid id);
    Task<LectureNoteMaterialDto> UploadAsync(Guid id, IRemoteStreamContent file, string type, string? caption);
    Task<MobileFileDto> GetFileAsync(Guid id, Guid materialId);
    Task DeleteFileAsync(Guid id, Guid materialId);
    Task ShareAsync(Guid id, ShareLectureNoteInput input);
    Task WithdrawAsync(Guid id);
}
