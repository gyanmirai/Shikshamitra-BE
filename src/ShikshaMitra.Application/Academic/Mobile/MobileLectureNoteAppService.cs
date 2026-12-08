using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Curriculum;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Mobile;

[Authorize]
[RemoteService(false)]
public class MobileLectureNoteAppService(
    MobileAcademicContextAppService context,
    IReadOnlyRepository<TeacherDiary, Guid> diaries,
    IReadOnlyRepository<LessonPlan, Guid> plans,
    IReadOnlyRepository<AssignedSubjectChapter, Guid> chapters,
    LectureNoteEvidenceStore evidence) : ApplicationService, IMobileLectureNoteAppService
{
    private sealed class SharedNote
    {
        public required TeacherDiary Diary { get; init; }
        public Guid ChapterId { get; init; }
        public Guid SubjectId { get; init; }
    }

    public async Task<MobilePage<MobileLectureNoteRow>> GetListAsync(Guid subjectId, MobileListInput input)
    {
        if (input.PageNumber < 1 || input.PageSize is < 1 or > 100)
            throw MobileAcademicContextAppService.Invalid("Supply a valid page and page size.");
        var placement = await context.ResolveAsync(input);
        var assignments = (await context.GetSubjectsAsync(placement)).Where(x => x.SubjectId == subjectId).ToList();
        if (assignments.Count == 0) throw new EntityNotFoundException(typeof(AssignedSubject), subjectId);
        var query = await SharedAsync(placement, [subjectId]);
        var count = await AsyncExecuter.CountAsync(query);
        var skip = (int)Math.Min((long)(input.PageNumber - 1) * input.PageSize, int.MaxValue);
        var rows = await AsyncExecuter.ToListAsync(query
            .OrderByDescending(x => x.Diary.LectureNoteDate).ThenByDescending(x => x.Diary.Id)
            .Skip(skip).Take(input.PageSize)
            .Select(x => new { x.Diary.Id, x.Diary.LectureNoteTitle, x.Diary.LectureNoteDate, x.Diary.LectureNoteFileCount, x.ChapterId }));
        var names = await ChapterNamesAsync(placement, assignments, rows.Select(x => x.ChapterId).Distinct().ToArray());
        return new()
        {
            StudentId = placement.Student.Id, AcademicYearId = placement.Year.Id, TotalCount = count,
            PageNumber = input.PageNumber, PageSize = input.PageSize,
            Items = rows.Select(x => new MobileLectureNoteRow(x.Id, x.LectureNoteTitle!, Date(x.LectureNoteDate),
                names.GetValueOrDefault(x.ChapterId), x.LectureNoteFileCount)).ToList()
        };
    }

    public async Task<MobileLectureNoteDetail> GetAsync(Guid id, MobileAcademicInput input)
    {
        var placement = await context.ResolveAsync(input);
        var assignments = await context.GetSubjectsAsync(placement);
        var note = await FindAsync(id, placement, assignments);
        var names = await ChapterNamesAsync(placement, assignments.Where(x => x.SubjectId == note.SubjectId).ToList(), [note.ChapterId]);
        return new(id, note.Diary.LectureNoteTitle!, Date(note.Diary.LectureNoteDate),
            names.GetValueOrDefault(note.ChapterId), note.Diary.LectureNoteSummary!, LectureNoteEvidenceStore.Read(note.Diary.LectureNoteFiles));
    }

    public async Task<MobileFileDto> GetFileAsync(Guid id, Guid materialId, MobileAcademicInput input, bool thumbnail = false)
    {
        var placement = await context.ResolveAsync(input);
        var note = await FindAsync(id, placement, await context.GetSubjectsAsync(placement));
        var file = LectureNoteEvidenceStore.Read(note.Diary.LectureNoteFiles).Find(x => x.Id == materialId)
            ?? throw new EntityNotFoundException(typeof(LectureNoteMaterialDto), materialId);
        return await evidence.ReadFileAsync(note.Diary.TenantId!.Value, id, file, thumbnail);
    }

    private async Task<SharedNote> FindAsync(Guid id, MobilePlacement placement, List<AssignedSubject> assignments)
    {
        var query = await SharedAsync(placement, assignments.Select(x => x.SubjectId).Distinct().ToArray());
        return await AsyncExecuter.SingleOrDefaultAsync(query.Where(x => x.Diary.Id == id))
            ?? throw new EntityNotFoundException(typeof(TeacherDiary), id);
    }

    private async Task<IQueryable<SharedNote>> SharedAsync(MobilePlacement placement, Guid[] subjects)
    {
        var tenantId = CurrentTenant.Id ?? throw new Volo.Abp.Authorization.AbpAuthorizationException();
        return from diary in await diaries.GetQueryableAsync()
               join plan in await plans.GetQueryableAsync() on diary.LessonPlanId equals plan.Id
               where diary.TenantId == tenantId && plan.TenantId == tenantId &&
                     diary.LectureNotePublishedAt != null && plan.Status == LessonPlanStatus.Approved &&
                     plan.AcademicYearId == placement.Year.Id && plan.StandardId == placement.StandardId &&
                     plan.DivisionId == placement.DivisionId && Enumerable.Contains(subjects, plan.SubjectId)
               select new SharedNote { Diary = diary, ChapterId = plan.ChapterId, SubjectId = plan.SubjectId };
    }

    private async Task<Dictionary<Guid, string>> ChapterNamesAsync(MobilePlacement placement, List<AssignedSubject> assignments, Guid[] ids)
    {
        if (ids.Length == 0) return [];
        var allowed = assignments.Select(x => x.Id).ToArray();
        var rows = await chapters.GetListAsync(x => x.TenantId == CurrentTenant.Id && Enumerable.Contains(ids, x.Id) &&
            Enumerable.Contains(allowed, x.AssignedSubjectId) && (x.PublishStatus == "Published" || x.PublishStatus == "published") &&
            (x.Visibility == "Students" || x.Visibility == "All" || placement.IsGuardian && x.Visibility == "Parents"));
        return rows.ToDictionary(x => x.Id, x => x.ChapterName);
    }

    private static DateOnly Date(DateTime? value) =>
        DateOnly.FromDateTime(LessonPlanCalendarDate.FromStoredInstant(value!.Value));
}
