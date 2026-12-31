using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using ShikshaMitra.Students;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Common;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.QuestionBank;
using ShikshaMitra.Academic.QuestionPapers;
using ShikshaMitra.Academic.Examination.SeatAllocation;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.Security.UserScope;
using ClassTeacherEntity = ShikshaMitra.Academic.ClassTeacher.ClassTeacher;

namespace ShikshaMitra.Academic.Dashboard;

public partial class AcademicDashboardAppService
{
    public async Task<ExamPassFailCountDto> GetSubjectPassFailChartFilteredAsync(Guid standardId, Guid divisionId, string examName)
    {
        var exams = await _examRepository.GetListAsync(e => e.StandardId == standardId && e.ExamName == examName);
        if (exams.Count == 0)
        {
            exams = await _examRepository.GetListAsync(e => e.ExamName == examName);
        }

        var examIds = exams.Select(e => e.Id).ToList();
        var results = await GetDashboardResultDetailsAsync(examIds, [divisionId]);

        if (results.Count == 0 && examIds.Count > 0)
        {
            results = await GetDashboardResultDetailsAsync(examIds);
        }

        int passed = results.Count(r => r.ResultStatus == ExamStudentResultStatus.Pass);
        int failed = results.Count(r => r.ResultStatus == ExamStudentResultStatus.Fail);

        return new ExamPassFailCountDto
        {
            Passed = passed,
            Failed = failed
        };
    }

    public async Task<ChapterCompletionFilteredDto> GetChapterCompletionChartFilteredAsync(Guid standardId, Guid divisionId)
    {
        var assignedSubjects = await _assignedSubjectRepository.GetListAsync(asub => asub.StandardId == standardId);
        var subjectIds = assignedSubjects.Select(assignment => assignment.SubjectId).Distinct().ToList();
        var subjectsList = await _subjectRepository.GetListAsync(subject => subjectIds.Contains(subject.Id));
        var subjectMap = subjectsList.ToDictionary(s => s.Id, s => s.Name);

        var chapterProgressList = await _chapterProgressRepository.GetListAsync(p => p.DivisionId == divisionId);
        var progressMap = chapterProgressList.ToDictionary(p => p.ChapterId, p => p.Progress);

        var result = new ChapterCompletionFilteredDto();
        var assignmentIds = assignedSubjects.Select(assignment => assignment.Id).ToList();
        var chapterQuery = await _chapterRepository.GetQueryableAsync();
        var chapters = await AsyncExecuter.ToListAsync(chapterQuery
            .Where(chapter => assignmentIds.Contains(chapter.AssignedSubjectId))
            .Select(chapter => new { chapter.Id, chapter.AssignedSubjectId }));
        var chaptersByAssignment = chapters.ToLookup(chapter => chapter.AssignedSubjectId);

        foreach (var asub in assignedSubjects)
        {
            subjectMap.TryGetValue(asub.SubjectId, out var subjectName);
            if (string.IsNullOrEmpty(subjectName)) continue;

            var subjectChapters = chaptersByAssignment[asub.Id];
            if (!subjectChapters.Any()) continue;

            int completed = 0;
            int pending = 0;

            foreach (var chapter in subjectChapters)
            {
                if (progressMap.TryGetValue(chapter.Id, out var progress) && progress == 100)
                {
                    completed++;
                }
                else
                {
                    pending++;
                }
            }

            result.Subjects.Add(new SubjectChapterCompletionDto
            {
                SubjectName = subjectName,
                CompletedChapters = completed,
                PendingChapters = pending
            });
        }

        return result;
    }

    private async Task<List<DashboardChapterProgress>> GetDashboardChapterProgressAsync()
    {
        var query = await GetTenantDashboardProgressQueryAsync();
        return await AsyncExecuter.ToListAsync(query.Select(progress =>
            new DashboardChapterProgress(progress.ChapterId, progress.DivisionId, progress.Progress)));
    }

    private async Task<List<DashboardLessonPlanCount>> GetDashboardLessonPlanCountsAsync(Guid? teacherId = null)
    {
        var query = await _lessonPlanRepository.GetQueryableAsync();
        if (teacherId.HasValue) query = query.Where(plan => plan.TeacherId == teacherId.Value);
        return await AsyncExecuter.ToListAsync(query.GroupBy(plan => plan.Status)
            .Select(group => new DashboardLessonPlanCount(group.Key, group.Count())));
    }

    private async Task<List<DashboardDiaryCount>> GetDashboardDiaryCountsAsync(Guid? teacherId = null)
    {
        var query = await _teacherDiaryRepository.GetQueryableAsync();
        if (teacherId.HasValue) query = query.Where(diary => diary.TeacherId == teacherId.Value);
        return await AsyncExecuter.ToListAsync(query.GroupBy(diary => diary.Status)
            .Select(group => new DashboardDiaryCount(group.Key, group.Count())));
    }

    private async Task<List<DashboardQuestionCount>> GetDashboardQuestionCountsAsync(
        IReadOnlyCollection<Guid>? standardIds = null, IReadOnlyCollection<Guid>? subjectIds = null)
    {
        var query = await _questionBankRepository.GetQueryableAsync();
        if (standardIds != null) query = query.Where(question => standardIds.Contains(question.StandardId));
        if (subjectIds != null) query = query.Where(question => subjectIds.Contains(question.SubjectId));
        return await AsyncExecuter.ToListAsync(query.GroupBy(question => question.Status)
            .Select(group => new DashboardQuestionCount(group.Key, group.Count())));
    }

    private async Task<List<DashboardPaperCount>> GetDashboardPaperCountsAsync(
        IReadOnlyCollection<Guid>? standardIds = null, IReadOnlyCollection<Guid>? subjectIds = null)
    {
        var query = await _questionPaperRepository.GetQueryableAsync();
        if (standardIds != null) query = query.Where(paper => standardIds.Contains(paper.StandardId));
        if (subjectIds != null) query = query.Where(paper => subjectIds.Contains(paper.SubjectId));
        return await AsyncExecuter.ToListAsync(query.GroupBy(paper => new { paper.Status, paper.IsLocked })
            .Select(group => new DashboardPaperCount(group.Key.Status, group.Key.IsLocked, group.Count())));
    }

    private async Task<List<DashboardSeatingCount>> GetDashboardSeatingCountsAsync()
    {
        var query = await _seatingPlanRepository.GetQueryableAsync();
        return await AsyncExecuter.ToListAsync(query.GroupBy(plan => new { plan.Status, plan.IsLocked })
            .Select(group => new DashboardSeatingCount(group.Key.Status, group.Key.IsLocked, group.Count())));
    }

    private async Task<List<DashboardExamResultCount>> GetDashboardResultCountsAsync(
        IReadOnlyCollection<Guid>? divisionIds = null, IReadOnlyCollection<Guid>? examIds = null)
    {
        var query = await _examResultDetailRepository.GetQueryableAsync();
        if (examIds != null)
        {
            if (examIds.Count == 0) return [];
            query = query.Where(result => examIds.Contains(result.ExamId));
        }
        if (divisionIds is { Count: > 0 })
        {
            query = query.Where(result => divisionIds.Contains(result.DivisionId));
        }
        return await AsyncExecuter.ToListAsync(query.GroupBy(result => new { result.ExamId, result.ResultStatus })
            .Select(group => new DashboardExamResultCount(group.Key.ExamId, group.Key.ResultStatus, group.Count())));
    }

    private async Task<List<DashboardResultDetail>> GetDashboardResultDetailsAsync(
        IReadOnlyCollection<Guid>? examIds = null,
        IReadOnlyCollection<Guid>? divisionIds = null)
    {
        var query = await _examResultDetailRepository.GetQueryableAsync();

        if (examIds is { Count: > 0 })
        {
            query = query.Where(result => examIds.Contains(result.ExamId));
        }

        if (divisionIds is { Count: > 0 })
        {
            query = query.Where(result => divisionIds.Contains(result.DivisionId));
        }

        return await AsyncExecuter.ToListAsync(
            query.Select(result => new DashboardResultDetail(
                result.Id,
                result.ExamId,
                result.StudentId,
                result.DivisionId,
                result.Percentage,
                result.ResultStatus)));
    }

    private sealed record DashboardResultDetail(
        Guid Id,
        Guid ExamId,
        Guid StudentId,
        Guid DivisionId,
        double Percentage,
        ExamStudentResultStatus ResultStatus);

    private sealed class DashboardReadinessMetrics
    {
        public int StudentCount { get; init; }
        public int MappedStudentCount { get; init; }
        public int TeacherCount { get; init; }
        public int SubjectCount { get; init; }
        public int AssignedSubjectCount { get; init; }
        public int SubjectTeacherReadyCount { get; init; }
        public int DivisionCount { get; init; }
        public int PublishedTimetableCount { get; init; }
        public int ActiveExamCount { get; init; }
        public int ProgressTrackedCount { get; init; }
        public int PublishedTaskCount { get; init; }
        public int CalendarSettingsCount { get; init; }
        public int ApprovedQuestionCount { get; init; }
        public int PublishedOrLockedPaperCount { get; init; }
        public int SubmittedDiaryCount { get; init; }
        public int ActiveLessonPlanCount { get; init; }
        public int ResultReadyExamCount { get; init; }
        public int RoomCount { get; init; }
        public int CompleteSeatingPlanCount { get; init; }
        public int SeatAllocationCount { get; init; }
    }

    private sealed record DashboardStudentCounts(int Total, int Mapped);
    private sealed record DashboardAssignedSubjectState(SubjectStatus Status, bool HasPrimaryTeacher);
    private sealed record DashboardExamSummary(Guid Id, string ExamName, ExamStatus Status, DateTime CreationTime);
    private sealed record DashboardChapterProgress(Guid ChapterId, Guid DivisionId, int Progress);
    private sealed record DashboardExamResultCount(Guid ExamId, ExamStudentResultStatus ResultStatus, int Count);
    private sealed record DashboardLessonPlanCount(LessonPlanStatus Status, int Count);
    private sealed record DashboardDiaryCount(TeacherDiaryStatus Status, int Count);
    private sealed record DashboardQuestionCount(QuestionStatus Status, int Count);
    private sealed record DashboardPaperCount(QuestionPaperStatus Status, bool IsLocked, int Count);
    private sealed record DashboardSeatingCount(SeatingPlanStatus Status, bool IsLocked, int Count);
}
