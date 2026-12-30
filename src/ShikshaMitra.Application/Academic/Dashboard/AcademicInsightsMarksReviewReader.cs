using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Dashboard;

[RemoteService(false)]
public class AcademicInsightsMarksReviewReader(IExamRepository exams, IRepository<ExamMarksWorkflowState, Guid> states,
    IRepository<Subject, Guid> subjects, IRepository<Division, Guid> divisions) : ApplicationService
{
    private const int PreviewSize = 5;

    internal async Task<AcademicInsightMarksReviewDto> ReadAsync(AcademicInsightsContext context, DateTime now,
        DateTime yearStart, DateTime yearEnd)
    {
        if (context.Divisions.Count == 0)
            return new(0, []);

        var allowed = context.Divisions.ToDictionary(division => division.Id, division => division.Label);
        var pending = await ReadPendingAsync(context, now, yearStart, yearEnd);
        var count = await AsyncExecuter.CountAsync(pending);
        if (count == 0)
            return new(0, []);

        var preview = await AsyncExecuter.ToListAsync(pending.OrderBy(item => item.QueuedAt).ThenBy(item => item.Id)
            .Take(PreviewSize));
        return new(count, preview.Select(item => new AcademicInsightMarksReviewItemDto(
            item.ExamId, item.StandardId, item.DivisionId, item.SubjectId, item.ExamName, item.SubjectName,
            allowed[item.DivisionId], DateOnly.FromDateTime(item.ExamDate),
            item.Status == ExamMarksWorkflowStatus.Submitted ? "submitted" : "underVerification")).ToList());
    }

    internal async Task<Dictionary<Guid, int>> ReadCountsByDivisionAsync(AcademicInsightsContext context, DateTime now,
        DateTime yearStart, DateTime yearEnd)
    {
        if (context.Divisions.Count == 0)
            return [];

        var pending = await ReadPendingAsync(context, now, yearStart, yearEnd);
        var counts = await AsyncExecuter.ToListAsync(pending.GroupBy(x => x.DivisionId)
            .Select(g => new { DivisionId = g.Key, Count = g.Count() }));
        return counts.ToDictionary(row => row.DivisionId, row => row.Count);
    }

    private sealed class PendingReview
    {
        public Guid Id { get; init; }
        public Guid ExamId { get; init; }
        public Guid StandardId { get; init; }
        public Guid DivisionId { get; init; }
        public Guid SubjectId { get; init; }
        public string ExamName { get; init; } = "";
        public string SubjectName { get; init; } = "";
        public DateTime ExamDate { get; init; }
        public ExamMarksWorkflowStatus Status { get; init; }
        public DateTime QueuedAt { get; init; }
    }

    private async Task<IQueryable<PendingReview>> ReadPendingAsync(AcademicInsightsContext context, DateTime now,
        DateTime yearStart, DateTime yearEnd)
    {
        var divisionIds = context.DivisionIds;
        var directDivisions = context.Divisions.Where(division => ExamAppService.CanAccessExam(division.StandardId,
            division.StageId, context.Input.EducationMediumId, [division.Id], context.Scope)).Select(division => division.Id).ToHashSet();
        var standardsForTeacherAccess = context.Divisions.Where(division => !directDivisions.Contains(division.Id))
            .Select(division => division.StandardId).Distinct().ToArray();
        var examQuery = (await exams.GetQueryableAsync()).Where(exam => exam.TenantId == context.TenantId);
        var teacherExamIds = await ReadPrimaryTeacherExamIdsAsync(examQuery, standardsForTeacherAccess);
        var directDivisionIds = directDivisions.ToArray();
        var institutionNow = ExamScheduleStatusResolver.GetInstitutionNow(now);
        var today = DateTime.SpecifyKind(institutionNow.Date, DateTimeKind.Utc);
        var currentSecond = institutionNow.Hour * 3600 + institutionNow.Minute * 60 + institutionNow.Second;
        var firstDate = DateTime.SpecifyKind(yearStart.Date, DateTimeKind.Utc);
        var lastDate = DateTime.SpecifyKind(yearEnd.Date, DateTimeKind.Utc);

        return
            from state in await states.GetQueryableAsync()
            join exam in examQuery on state.ExamId equals exam.Id
            join division in await divisions.GetQueryableAsync() on state.DivisionId equals division.Id
            join subject in await subjects.GetQueryableAsync() on state.SubjectId equals subject.Id
            let paperDate = exam.ExamSubjects.Where(paper => paper.SubjectId == state.SubjectId && paper.ExamDate.HasValue &&
                paper.ExamDate.Value.Date >= firstDate && paper.ExamDate.Value.Date <= lastDate)
                .Min(paper => paper.ExamDate)
            let examDate = paperDate ?? exam.ExamSubjects.Where(paper => paper.ExamDate.HasValue &&
                paper.ExamDate.Value.Date >= firstDate && paper.ExamDate.Value.Date <= lastDate)
                .Min(paper => paper.ExamDate)
            where state.TenantId == context.TenantId &&
                division.TenantId == context.TenantId && subject.TenantId == context.TenantId &&
                Enumerable.Contains(divisionIds, state.DivisionId) && division.StandardId == exam.StandardId &&
                (Enumerable.Contains(directDivisionIds, state.DivisionId) || teacherExamIds.Contains(exam.Id)) &&
                exam.ExamDivisions.Any(entry => entry.DivisionId == state.DivisionId) &&
                exam.ExamSubjects.Any(entry => entry.SubjectId == state.SubjectId) && examDate.HasValue &&
                (state.Status == ExamMarksWorkflowStatus.Submitted || state.Status == ExamMarksWorkflowStatus.UnderVerification) &&
                (exam.Status == ExamStatus.Published || exam.Status == ExamStatus.Completed) &&
                !exam.ExamSubjects.Any(entry => entry.ExamDate.HasValue &&
                    (entry.ExamDate.Value.Date > today ||
                     entry.ExamDate.Value.Date == today && (!entry.EndTime.HasValue ||
                        entry.EndTime.Value.Hour * 3600 + entry.EndTime.Value.Minute * 60 + entry.EndTime.Value.Second >= currentSecond)))
            select new PendingReview
            {
                Id = state.Id, ExamId = state.ExamId, StandardId = exam.StandardId, DivisionId = state.DivisionId,
                SubjectId = state.SubjectId, ExamName = exam.ExamName,
                SubjectName = subject.Name, ExamDate = examDate!.Value, Status = state.Status,
                QueuedAt = state.LastModificationTime ?? state.CreationTime
            };
    }

    private async Task<IQueryable<Guid>> ReadPrimaryTeacherExamIdsAsync(IQueryable<Exam> examsInScope, Guid[] standards)
    {
        var examIds = examsInScope.Where(_ => false).Select(exam => exam.Id);
        if (standards.Length == 0)
            return examIds;

        var assignments = await LazyServiceProvider.LazyGetRequiredService<ExamAppService>()
            .GetCurrentPrimaryTeacherSubjectIdsByStandardAsync(standards);
        foreach (var (standardId, assignedSubjects) in assignments)
        {
            var subjectIds = assignedSubjects.ToArray();
            examIds = examIds.Concat(examsInScope.Where(exam => exam.StandardId == standardId &&
                exam.ExamSubjects.Any() && exam.ExamSubjects.All(paper => Enumerable.Contains(subjectIds, paper.SubjectId)))
                .Select(exam => exam.Id));
        }
        return examIds;
    }
}
