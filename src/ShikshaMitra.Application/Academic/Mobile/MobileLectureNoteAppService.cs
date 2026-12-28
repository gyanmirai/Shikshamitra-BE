using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Timetable.Portal;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.HR.Employees;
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
    LectureNoteEvidenceStore evidence,
    IPortalTimetableAppService timetable,
    IRepository<Employee, Guid> employees,
    ITimetableRepository timetables,
    IRepository<SubstitutionRequest, Guid> substitutions) : ApplicationService, IMobileLectureNoteAppService
{
    private sealed class DiaryNote
    {
        public required TeacherDiary Diary { get; init; }
        public Guid ChapterId { get; init; }
        public Guid SubjectId { get; init; }
        public Guid? TimetableSlotId { get; init; }
        public required string PlanTopic { get; init; }
    }

    public async Task<MobilePage<MobileLectureNoteRow>> GetListAsync(Guid subjectId, MobileListInput input)
    {
        if (input.PageNumber < 1 || input.PageSize is < 1 or > 100)
            throw MobileAcademicContextAppService.Invalid("Supply a valid page and page size.");
        var placement = await context.ResolveAsync(input);
        var assignments = (await context.GetSubjectsAsync(placement)).Where(x => x.SubjectId == subjectId).ToList();
        if (assignments.Count == 0) throw new EntityNotFoundException(typeof(AssignedSubject), subjectId);
        var query = await VisibleDiariesAsync(placement, [subjectId]);
        var count = await AsyncExecuter.CountAsync(query);
        var skip = (int) Math.Min((long) (input.PageNumber - 1) * input.PageSize, int.MaxValue);
        var rows = await AsyncExecuter.ToListAsync(query
            .OrderByDescending(x => x.Diary.ActualDate).ThenByDescending(x => x.Diary.Id)
            .Skip(skip).Take(input.PageSize)
            .Select(x => new { x.Diary.Id, x.Diary.ActualTopicCovered, x.Diary.ActualDate, x.Diary.EvidenceFiles, x.ChapterId, x.PlanTopic }));
        var names = await ChapterNamesAsync(placement, assignments, rows.Select(x => x.ChapterId).Distinct().ToArray());
        return new()
        {
            StudentId = placement.Student.Id,
            AcademicYearId = placement.Year.Id,
            TotalCount = count,
            PageNumber = input.PageNumber,
            PageSize = input.PageSize,
            Items = rows.Select(x => new MobileLectureNoteRow(x.Id, Title(x.ActualTopicCovered, x.PlanTopic), Date(x.ActualDate),
                names.GetValueOrDefault(x.ChapterId), LectureNoteEvidenceStore.Read(x.EvidenceFiles).Count)).ToList()
        };
    }

    public async Task<MobilePage<MobileLectureNoteByDateRow>> GetListByDateAsync(MobileListInput input)
    {
        if (input.Date is not { } date)
            throw MobileAcademicContextAppService.Invalid("Supply a lecture-note date.");
        if (input.PageNumber < 1 || input.PageSize is < 1 or > 100)
            throw MobileAcademicContextAppService.Invalid("Supply a valid page and page size between 1 and 100.");

        var placement = await context.ResolveAsync(input);
        var assignments = await context.GetSubjectsAsync(placement);
        var subjectIds = assignments.Select(x => x.SubjectId).Distinct().ToArray();
        var (startUtc, endUtc) = LessonPlanCalendarDate.UtcRange(date);
        var schedule = await timetable.GetScheduleAsync(new PortalTimetableScheduleInput
        {
            StudentId = placement.Student.Id,
            AcademicYearId = placement.Year.Id,
            FromDate = date,
            ToDate = date
        });
        var periods = schedule.Days.SelectMany(x => x.Periods)
            .Where(x => x.PeriodType == "class" && x.Subject != null)
            .OrderBy(x => x.StartDateTime).ThenBy(x => x.PeriodNumber).ToList();
        var slotIds = periods.Where(x => x.TimetableSlotId.HasValue).Select(x => x.TimetableSlotId!.Value).Distinct().ToArray();
        var planRows = slotIds.Length == 0
            ? []
            : await AsyncExecuter.ToListAsync((await plans.GetQueryableAsync()).Where(x =>
                x.TenantId == CurrentTenant.Id && x.AcademicYearId == placement.Year.Id &&
                x.StandardId == placement.StandardId && x.DivisionId == placement.DivisionId &&
                x.Status == LessonPlanStatus.Approved && x.PlannedDate >= startUtc && x.PlannedDate < endUtc &&
                x.TimetableSlotId.HasValue && Enumerable.Contains(slotIds, x.TimetableSlotId.Value) &&
                Enumerable.Contains(subjectIds, x.SubjectId)));
        var planIds = planRows.Select(x => x.Id).ToArray();
        var diaryRows = planIds.Length == 0
            ? []
            : await diaries.GetListAsync(x => x.TenantId == CurrentTenant.Id &&
                Enumerable.Contains(planIds, x.LessonPlanId) &&
                (x.Status == TeacherDiaryStatus.Draft || x.Status == TeacherDiaryStatus.Submitted));
        var plansBySlotSubject = planRows.GroupBy(x => (x.TimetableSlotId, x.SubjectId))
            .ToDictionary(x => x.Key, x => x.OrderByDescending(plan => plan.CreationTime).First());
        var diariesByPlan = diaryRows.ToDictionary(x => x.LessonPlanId);
        var chapterNames = await PlannedChapterNamesAsync(assignments, planRows.Select(x => x.ChapterId).Distinct().ToArray());
        var rows = periods.Select(period =>
        {
            var subject = period.Subject!;
            var plan = period.TimetableSlotId.HasValue
                ? plansBySlotSubject.GetValueOrDefault((period.TimetableSlotId, subject.Id))
                : null;
            var diary = plan == null ? null : diariesByPlan.GetValueOrDefault(plan.Id);
            var isSubmitted = diary?.Status == TeacherDiaryStatus.Submitted;
            var materials = isSubmitted ? LectureNoteEvidenceStore.Read(diary!.EvidenceFiles) : [];
            var summary = isSubmitted ? diary!.ActualContentSummary : null;
            return new MobileLectureNoteByDateRow(
                period.PeriodId,
                period.PeriodNumber,
                period.StartDateTime,
                subject.Id,
                subject.Name,
                diary?.Id,
                diary?.Status.ToString(),
                diary == null ? plan?.Topic : Title(diary.ActualTopicCovered, plan!.Topic),
                date,
                plan == null ? null : chapterNames.GetValueOrDefault(plan.ChapterId),
                materials.Count,
                !string.IsNullOrWhiteSpace(summary) || materials.Count > 0,
                (period.ReplacementTeacher ?? period.Teacher)?.Name);
        }).ToList();
        var count = rows.Count;
        var skip = (int) Math.Min((long) (input.PageNumber - 1) * input.PageSize, int.MaxValue);

        return new()
        {
            StudentId = placement.Student.Id,
            AcademicYearId = placement.Year.Id,
            TotalCount = count,
            PageNumber = input.PageNumber,
            PageSize = input.PageSize,
            Items = rows.Skip(skip).Take(input.PageSize).ToList()
        };
    }

    public async Task<MobileLectureNoteDetail> GetAsync(Guid id, MobileAcademicInput input)
    {
        var placement = await context.ResolveAsync(input);
        var assignments = await context.GetSubjectsAsync(placement);
        var note = await FindAsync(id, placement, assignments);
        var names = await ChapterNamesAsync(placement, assignments.Where(x => x.SubjectId == note.SubjectId).ToList(), [note.ChapterId]);
        var teacherName = await TeacherNameAsync(note, placement);
        return new(id, Title(note.Diary.ActualTopicCovered, note.PlanTopic), Date(note.Diary.ActualDate),
            names.GetValueOrDefault(note.ChapterId), note.Diary.ActualContentSummary ?? "", LectureNoteEvidenceStore.Read(note.Diary.EvidenceFiles), teacherName);
    }

    private async Task<string?> TeacherNameAsync(DiaryNote note, MobilePlacement placement)
    {
        if (!note.Diary.ClassConducted) return null;
        var teacherId = note.Diary.TeacherId;
        if (note.TimetableSlotId is { } slotId)
        {
            var date = Date(note.Diary.ActualDate).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var query = from schedule in await timetables.GetQueryableAsync()
                        from slot in schedule.Slots
                        from subject in slot.Subjects
                        join duty in await substitutions.GetQueryableAsync() on (Guid?)subject.Id equals duty.TimetableSlotSubjectId
                        where schedule.TenantId == CurrentTenant.Id && duty.TenantId == CurrentTenant.Id &&
                              schedule.StandardId == placement.StandardId && schedule.DivisionId == placement.DivisionId &&
                              duty.AcademicYearId == placement.Year.Id && duty.StandardId == placement.StandardId &&
                              duty.DivisionId == placement.DivisionId && duty.Date == date &&
                              slot.Id == slotId && subject.SubjectId == note.SubjectId &&
                              duty.TimetableId == schedule.Id && duty.TimetableSlotId == slot.Id &&
                              duty.SubjectId == subject.SubjectId &&
                              duty.StartTime == slot.StartTime && duty.EndTime == slot.EndTime &&
                              duty.SubstituteTeacherId.HasValue
                        select duty;
            var confirmed = (await AsyncExecuter.ToListAsync(query)).Where(EffectiveTimetableDay.IsConfirmed).Take(2).ToList();
            if (confirmed.Count > 1) return null;
            if (confirmed.SingleOrDefault() is { } replacement)
            {
                if (!string.IsNullOrWhiteSpace(replacement.SubstituteTeacherName))
                    return replacement.SubstituteTeacherName.Trim();
                teacherId = replacement.SubstituteTeacherId!.Value;
            }
        }

        var teacher = await AsyncExecuter.SingleOrDefaultAsync((await employees.GetQueryableAsync())
            .Where(x => x.TenantId == CurrentTenant.Id && x.Id == teacherId)
            .Select(x => new { x.FirstName, x.LastName }));
        if (teacher == null) return null;
        var name = string.Join(" ", new[] { teacher.FirstName, teacher.LastName }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    public async Task<MobileFileDto> GetFileAsync(Guid id, Guid materialId, MobileAcademicInput input, bool thumbnail = false)
    {
        var placement = await context.ResolveAsync(input);
        var note = await FindAsync(id, placement, await context.GetSubjectsAsync(placement));
        var file = LectureNoteEvidenceStore.Read(note.Diary.EvidenceFiles).Find(x => x.Id == materialId)
            ?? throw new EntityNotFoundException(typeof(LectureNoteMaterialDto), materialId);
        return await evidence.ReadFileAsync(note.Diary.TenantId!.Value, id, file, thumbnail);
    }

    private async Task<DiaryNote> FindAsync(Guid id, MobilePlacement placement, List<AssignedSubject> assignments)
    {
        var query = await VisibleDiariesAsync(placement, assignments.Select(x => x.SubjectId).Distinct().ToArray());
        return await AsyncExecuter.SingleOrDefaultAsync(query.Where(x => x.Diary.Id == id))
            ?? throw new EntityNotFoundException(typeof(TeacherDiary), id);
    }

    private async Task<IQueryable<DiaryNote>> VisibleDiariesAsync(MobilePlacement placement, Guid[] subjects)
    {
        var tenantId = CurrentTenant.Id ?? throw new Volo.Abp.Authorization.AbpAuthorizationException();
        return from diary in await diaries.GetQueryableAsync()
               join plan in await plans.GetQueryableAsync() on diary.LessonPlanId equals plan.Id
               where diary.TenantId == tenantId && plan.TenantId == tenantId &&
                     diary.Status == TeacherDiaryStatus.Submitted &&
                     (!string.IsNullOrWhiteSpace(diary.ActualContentSummary) ||
                         diary.EvidenceFiles != null && diary.EvidenceFiles != "[]") &&
                     plan.Status == LessonPlanStatus.Approved &&
                     plan.AcademicYearId == placement.Year.Id && plan.StandardId == placement.StandardId &&
                     plan.DivisionId == placement.DivisionId && Enumerable.Contains(subjects, plan.SubjectId)
               select new DiaryNote { Diary = diary, ChapterId = plan.ChapterId, SubjectId = plan.SubjectId, PlanTopic = plan.Topic,
                   TimetableSlotId = plan.TimetableSlotId };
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

    private async Task<Dictionary<Guid, string>> PlannedChapterNamesAsync(List<AssignedSubject> assignments, Guid[] ids)
    {
        if (ids.Length == 0) return [];
        var allowed = assignments.Select(x => x.Id).ToArray();
        var rows = await chapters.GetListAsync(x => x.TenantId == CurrentTenant.Id &&
            Enumerable.Contains(ids, x.Id) && Enumerable.Contains(allowed, x.AssignedSubjectId));
        return rows.ToDictionary(x => x.Id, x => x.ChapterName);
    }

    private static string Title(string? topic, string planTopic) =>
        string.IsNullOrWhiteSpace(topic) ? planTopic : topic;

    private static DateOnly Date(DateTime value) =>
        DateOnly.FromDateTime(LessonPlanCalendarDate.FromStoredInstant(value));
}
