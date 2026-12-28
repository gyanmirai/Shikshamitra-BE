using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Reports;

public partial class AcademicReportGenerator
{
    private sealed record ExamReportOutcome(double Total, double Obtained, double Percentage,
        string Grade, ExamStudentResultStatus Status);

    private static bool RequiresAuthoritativeOutcome(string type) =>
        type is AcademicReportTypes.ResultList or AcademicReportTypes.ResultListWithSubjectSmall;

    private static bool RequiresAuthoritativeSummaryOutcome(string type) => type is
        AcademicReportTypes.GenderWiseGradeAnalysis or AcademicReportTypes.ResultStatisticsReport or
        AcademicReportTypes.ExamSummaryReport or AcademicReportTypes.ResultListPassFailOverallAnalysis;

    private async IAsyncEnumerable<ExamExportStudentTotal> EnrichExamSummaryOutcomesAsync(
        IAsyncEnumerable<ExamExportStudentTotal> source, Exam exam, ExamReportData data, IQueryable<ExamMark> marks,
        int batchSize, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var batch = new List<ExamExportStudentTotal>(batchSize);
        await foreach (var student in source.WithCancellation(cancellationToken))
        {
            batch.Add(student);
            if (batch.Count < batchSize) continue;
            foreach (var row in await LoadSummaryOutcomeBatchAsync(exam, data, marks, batch, cancellationToken)) yield return row;
            batch.Clear();
        }
        if (batch.Count > 0)
            foreach (var row in await LoadSummaryOutcomeBatchAsync(exam, data, marks, batch, cancellationToken)) yield return row;
    }

    private async Task<List<ExamExportStudentTotal>> LoadSummaryOutcomeBatchAsync(Exam exam, ExamReportData data,
        IQueryable<ExamMark> marks, IReadOnlyCollection<ExamExportStudentTotal> batch, CancellationToken cancellationToken)
    {
        var ids = batch.Select(student => student.StudentId).ToList();
        var projected = await asyncExecuter.ToListAsync(marks.Where(mark => ids.Contains(mark.StudentId))
            .Select(mark => new { mark.Id, mark.StudentId, mark.SubjectId, mark.DivisionId, mark.MarksObtained,
                mark.IsAbsent, mark.AttendanceStatus, mark.Feedback, mark.TenantId }), cancellationToken);
        var batchMarks = projected.Select(record =>
        {
            var mark = new ExamMark(record.Id, exam.Id, record.StudentId, record.SubjectId, record.DivisionId,
                record.MarksObtained, record.IsAbsent, record.Feedback, record.TenantId);
            if (record.AttendanceStatus != ExamAttendanceStatus.Present) mark.UpdateAttendance(record.AttendanceStatus);
            return mark;
        }).ToList();
        var applicable = await subjectApplicabilityResolver.ResolveAsync(exam, ids, readOnly: true);
        var outcomes = await LoadExamOutcomesAsync(exam.Id, data with { Marks = batchMarks, ApplicableSubjectIdsByStudent = applicable }, cancellationToken);
        return batch.Select(student => outcomes.TryGetValue(student.StudentId, out var outcome)
            ? student with { Obtained = outcome.Obtained, IsAbsent = outcome.Status == ExamStudentResultStatus.Absent, Outcome = outcome }
            : student).ToList();
    }

    private async Task<Dictionary<Guid, ExamReportOutcome>> LoadExamOutcomesAsync(Guid examId, ExamReportData data,
        CancellationToken cancellationToken = default)
    {
        var studentIds = data.Marks.Select(mark => mark.StudentId).Distinct().ToList();
        var divisionIds = data.Marks.Select(mark => mark.DivisionId).Distinct().ToList();
        if (studentIds.Count == 0) return [];

        var details = await resultDetailRepository.GetQueryableAsync();
        var headers = await resultHeaderRepository.GetQueryableAsync();
        var saved = await asyncExecuter.ToListAsync(from detail in details
            join header in headers on detail.ResultHeaderId equals header.Id
            where detail.ExamId == examId && header.ExamId == examId && studentIds.Contains(detail.StudentId) &&
                divisionIds.Contains(detail.DivisionId) && header.DivisionId == detail.DivisionId
            select new { detail.StudentId, detail.DivisionId, detail.TotalMaxMarks, detail.TotalObtainedMarks,
                detail.Percentage, detail.Grade, detail.ResultStatus, header.GeneratedOn }, cancellationToken);
        var savedByStudentDivision = saved.GroupBy(detail => (detail.StudentId, detail.DivisionId)).ToDictionary(
            group => group.Key, group => group.OrderByDescending(detail => detail.GeneratedOn).First());
        var outcomes = new Dictionary<Guid, ExamReportOutcome>();
        foreach (var marks in data.Marks.GroupBy(mark => mark.StudentId))
        {
            var divisions = marks.Select(mark => mark.DivisionId).Distinct().ToList();
            if (divisions.Count == 1 && savedByStudentDivision.TryGetValue((marks.Key, divisions[0]), out var result))
            {
                outcomes[marks.Key] = new(result.TotalMaxMarks, result.TotalObtainedMarks, result.Percentage,
                    result.Grade, result.ResultStatus);
                continue;
            }

            var applicable = data.ApplicableSubjectIdsByStudent.GetValueOrDefault(marks.Key);
            var papers = applicable == null ? data.ExamSubjects : data.ExamSubjects.Where(paper => applicable.Contains(paper.SubjectId)).ToList();
            var (total, obtained, status) = ExamResultAppService.CalculateStudentOutcome(papers, marks.ToList());
            var percentage = total > 0 ? Math.Round(obtained / total * 100, 2) : 0;
            var grade = status == ExamStudentResultStatus.Absent ? "—" : ComputeGrade(obtained, total, data.DefaultGradeRanges);
            outcomes[marks.Key] = new(total, obtained, percentage, grade, status);
        }
        return outcomes;
    }

    private async Task<Dictionary<Guid, ExamReportOutcome>> LoadStudentHistoryOutcomesAsync(
        Exam exam, List<ExamMark> marks, CancellationToken cancellationToken = default)
    {
        var ids = marks.Select(mark => mark.StudentId).Distinct().ToList();
        var applicable = await subjectApplicabilityResolver.ResolveAsync(exam, ids, readOnly: true);
        var subjects = exam.ExamSubjects.ToList();
        var scale = exam.GradingScaleId.HasValue
            ? await asyncExecuter.FirstOrDefaultAsync((await gradingScaleRepository.WithDetailsAsync(item => item.GradeRanges))
                .Where(item => item.Id == exam.GradingScaleId.Value), cancellationToken)
            : null;
        var data = new ExamReportData(subjects, subjects.Sum(subject => subject.TotalMarks ?? 0),
            subjects.Sum(subject => subject.PassingMarks ?? 0), marks, [], [], applicable,
            scale?.GradeRanges?.ToList());
        return await LoadExamOutcomesAsync(exam.Id, data, cancellationToken);
    }
}
