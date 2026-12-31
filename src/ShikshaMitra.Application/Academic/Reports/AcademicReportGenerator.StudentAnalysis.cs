using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Academic.Reports;

public partial class AcademicReportGenerator
{
    private async Task<AcademicReportPreviewDto> BuildBrightStudentAnalysisAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Rank", Label = "Rank" },
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "RollNo", Label = "Roll No" },
            new() { Id = "Percentage", Label = "Percentage" },
            new() { Id = "Grade", Label = "Grade" },
            new() { Id = "TotalMarks", Label = "Total Marks" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var targetGrade = request.Filters.Grade;

        var ranked = data.Marks
            .GroupBy(m => m.StudentId)
            .Where(g => data.StudentMap.ContainsKey(g.Key))
            .Select(g =>
            {
                var student = data.StudentMap[g.Key];
                var isAbsent = g.All(m => m.IsAbsent);
                var obtained = isAbsent ? 0 : g.Where(m => !m.IsAbsent).Sum(m => m.MarksObtained ?? 0);
                var pct = data.TotalMaxMarks > 0 ? Math.Round(obtained / data.TotalMaxMarks * 100, 2) : 0;
                var grade = isAbsent ? "—" : ComputeGrade(obtained, data.TotalMaxMarks, data.DefaultGradeRanges);
                return (student, obtained, pct, grade, isAbsent);
            })
            .Where(x => !x.isAbsent)
            .Where(x => string.IsNullOrWhiteSpace(targetGrade) || x.grade.Equals(targetGrade, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.pct)
            .ToList();

        var rows = ranked.Select((x, i) => new Dictionary<string, string?>
        {
            { "Rank", (i + 1).ToString() },
            { "StudentName", BuildStudentName(x.student) },
            { "RollNo", x.student.RollNo?.ToString() ?? "—" },
            { "Percentage", $"{x.pct}%" },
            { "Grade", x.grade },
            { "TotalMarks", x.obtained.ToString("F2") }
        }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildBrightStudentListSubjectWiseAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Rank", Label = "Rank" },
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "Marks", Label = "Marks" },
            new() { Id = "Percentage", Label = "Percentage" },
            new() { Id = "Grade", Label = "Grade" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var targetGrade = request.Filters.Grade;
        var subjectMaxMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.TotalMarks ?? 0);

        var marksToUse = data.Marks.AsEnumerable();
        if (request.Filters.SubjectIds?.Any() == true)
            marksToUse = marksToUse.Where(m => request.Filters.SubjectIds.Contains(m.SubjectId));

        var rows = new List<Dictionary<string, string?>>();
        foreach (var subjectGroup in marksToUse
            .Where(m => data.StudentMap.ContainsKey(m.StudentId) && !m.IsAbsent)
            .GroupBy(m => m.SubjectId)
            .OrderBy(g => data.SubjectNames.GetValueOrDefault(g.Key, "")))
        {
            var subjectName = data.SubjectNames.GetValueOrDefault(subjectGroup.Key, "—");
            var subjectMax = subjectMaxMap.GetValueOrDefault(subjectGroup.Key, 0);

            var ranked = subjectGroup
                .Select(m =>
                {
                    var obtained = m.MarksObtained ?? 0;
                    var pct = subjectMax > 0 ? Math.Round(obtained / subjectMax * 100, 2) : 0;
                    var grade = ComputeGrade(obtained, subjectMax, data.DefaultGradeRanges);
                    return (m, obtained, pct, grade);
                })
                .Where(x => string.IsNullOrWhiteSpace(targetGrade) || x.grade.Equals(targetGrade, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.obtained)
                .ToList();

            rows.AddRange(ranked.Select((x, i) => new Dictionary<string, string?>
            {
                { "Rank", (i + 1).ToString() },
                { "StudentName", BuildStudentName(data.StudentMap[x.m.StudentId]) },
                { "Subject", subjectName },
                { "Marks", x.obtained.ToString("F2") },
                { "Percentage", $"{x.pct}%" },
                { "Grade", x.grade }
            }));
        }

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildWeakStudentAnalysisAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "Percentage", Label = "Percentage" },
            new() { Id = "Grade", Label = "Grade" },
            new() { Id = "FailedSubjects", Label = "Failed Subjects" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var subjectPassMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.PassingMarks ?? 0);

        var rows = data.Marks
            .GroupBy(m => m.StudentId)
            .Where(g => data.StudentMap.ContainsKey(g.Key))
            .Select(g =>
            {
                var student = data.StudentMap[g.Key];
                var isAbsent = g.All(m => m.IsAbsent);
                var obtained = isAbsent ? 0 : g.Where(m => !m.IsAbsent).Sum(m => m.MarksObtained ?? 0);
                var pct = data.TotalMaxMarks > 0 ? Math.Round(obtained / data.TotalMaxMarks * 100, 2) : 0;
                var grade = isAbsent ? "—" : ComputeGrade(obtained, data.TotalMaxMarks, data.DefaultGradeRanges);
                var failedSubjects = g
                    .Where(m => !m.IsAbsent && (m.MarksObtained ?? 0) < subjectPassMap.GetValueOrDefault(m.SubjectId, 0))
                    .Select(m => data.SubjectNames.GetValueOrDefault(m.SubjectId, "—"))
                    .ToList();
                return (student, pct, grade, failedSubjects, isAbsent);
            })
            .Where(x => x.failedSubjects.Any() || x.isAbsent)
            .OrderBy(x => x.pct)
            .Select(x => new Dictionary<string, string?>
            {
                { "StudentName", BuildStudentName(x.student) },
                { "Percentage", x.isAbsent ? "Absent" : $"{x.pct}%" },
                { "Grade", x.grade },
                { "FailedSubjects", x.isAbsent ? "Absent" : string.Join(", ", x.failedSubjects) }
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildWeakStudentAnalysisSubjectWiseAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "TotalMarks", Label = "Total Marks" },
            new() { Id = "ObtainedMarks", Label = "Obtained Marks" },
            new() { Id = "PassingMarks", Label = "Passing Marks" },
            new() { Id = "GapMarks", Label = "Gap Marks" },
            new() { Id = "Status", Label = "Status" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var subjectPassMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.PassingMarks ?? 0);
        var subjectMaxMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.TotalMarks ?? 0);

        var marksToUse = data.Marks.AsEnumerable();
        if (request.Filters.SubjectIds?.Any() == true)
            marksToUse = marksToUse.Where(m => request.Filters.SubjectIds.Contains(m.SubjectId));

        var rows = marksToUse
            .Where(m => data.StudentMap.ContainsKey(m.StudentId) && !m.IsAbsent)
            .Select(m =>
            {
                var student = data.StudentMap[m.StudentId];
                var subjectName = data.SubjectNames.GetValueOrDefault(m.SubjectId, "—");
                var totalMarks = subjectMaxMap.GetValueOrDefault(m.SubjectId, 0);
                var passingMarks = subjectPassMap.GetValueOrDefault(m.SubjectId, 0);
                var obtained = m.MarksObtained ?? 0;
                var gap = Math.Max(0, passingMarks - obtained);
                var status = obtained >= passingMarks ? "Pass" : "Fail";
                return (student, subjectName, totalMarks, obtained, passingMarks, gap, status);
            })
            .Where(x => x.status == "Fail")
            .OrderBy(x => BuildStudentName(x.student))
            .ThenBy(x => x.subjectName)
            .Select(x => new Dictionary<string, string?>
            {
                { "StudentName", BuildStudentName(x.student) },
                { "Subject", x.subjectName },
                { "TotalMarks", x.totalMarks.ToString("F0") },
                { "ObtainedMarks", x.obtained.ToString("F2") },
                { "PassingMarks", x.passingMarks.ToString("F0") },
                { "GapMarks", x.gap.ToString("F2") },
                { "Status", x.status }
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildStudentGradeAnalysisAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Grade", Label = "Grade" },
            new() { Id = "StudentCount", Label = "Student Count" },
            new() { Id = "Percentage", Label = "Percentage" },
            new() { Id = "HighestMarks", Label = "Highest Marks" },
            new() { Id = "LowestMarks", Label = "Lowest Marks" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var studentTotals = data.Marks
            .GroupBy(m => m.StudentId)
            .Where(g => data.StudentMap.ContainsKey(g.Key))
            .Select(g =>
            {
                var isAbsent = g.All(m => m.IsAbsent);
                var obtained = isAbsent ? 0 : g.Where(m => !m.IsAbsent).Sum(m => m.MarksObtained ?? 0);
                var grade = isAbsent ? "Absent" : ComputeGrade(obtained, data.TotalMaxMarks, data.DefaultGradeRanges);
                return (obtained, grade, isAbsent);
            }).ToList();

        var total = studentTotals.Count;
        var gradeOrder = new[] { "A+", "A", "B+", "B", "C+", "C", "D", "F", "Absent" };

        var rows = gradeOrder
            .Select(g =>
            {
                var group = studentTotals.Where(x => x.grade == g).ToList();
                var count = group.Count;
                if (count == 0) return null;
                var pct = total > 0 ? Math.Round((double)count / total * 100, 2) : 0;
                var present = group.Where(x => !x.isAbsent).ToList();
                var highest = present.Any() ? present.Max(x => x.obtained) : 0;
                var lowest = present.Any() ? present.Min(x => x.obtained) : 0;
                return new Dictionary<string, string?>
                {
                    { "Grade", g },
                    { "StudentCount", count.ToString() },
                    { "Percentage", $"{pct}%" },
                    { "HighestMarks", present.Any() ? highest.ToString("F2") : "—" },
                    { "LowestMarks", present.Any() ? lowest.ToString("F2") : "—" }
                };
            })
            .Where(r => r is not null)
            .Select(r => r!)
            .ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildResultListPassFailOverallAnalysisAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "TotalStudents", Label = "Total Students" },
            new() { Id = "Appeared", Label = "Appeared" },
            new() { Id = "Passed", Label = "Passed" },
            new() { Id = "Failed", Label = "Failed" },
            new() { Id = "PassPercentage", Label = "Pass %" },
            new() { Id = "FailPercentage", Label = "Fail %" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var studentTotals = data.Marks
            .GroupBy(m => m.StudentId)
            .Select(g =>
            {
                var isAbsent = g.All(m => m.IsAbsent);
                var obtained = isAbsent ? 0 : g.Where(m => !m.IsAbsent).Sum(m => m.MarksObtained ?? 0);
                var passed = !isAbsent && obtained >= data.TotalPassMarks;
                return (isAbsent, passed);
            }).ToList();

        var total = studentTotals.Count;
        var absent = studentTotals.Count(s => s.isAbsent);
        var appeared = total - absent;
        var passed = studentTotals.Count(s => s.passed);
        var failed = appeared - passed;
        var passPct = total > 0 ? Math.Round((double)passed / total * 100, 2) : 0;
        var failPct = total > 0 ? Math.Round((double)failed / total * 100, 2) : 0;

        var rows = new List<Dictionary<string, string?>>
        {
            new()
            {
                { "TotalStudents", total.ToString() },
                { "Appeared", appeared.ToString() },
                { "Passed", passed.ToString() },
                { "Failed", failed.ToString() },
                { "PassPercentage", $"{passPct}%" },
                { "FailPercentage", $"{failPct}%" }
            }
        };

        payload.TotalCount = 1;
        payload.Page = 1;
        payload.PageSize = 1;
        payload.Rows = rows;
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildResultListOverallGradeAnalysisAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Grade", Label = "Grade" },
            new() { Id = "StudentCount", Label = "Student Count" },
            new() { Id = "Percentage", Label = "Percentage" },
            new() { Id = "RankRange", Label = "Rank Range" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var ranked = data.Marks
            .GroupBy(m => m.StudentId)
            .Where(g => data.StudentMap.ContainsKey(g.Key))
            .Select(g =>
            {
                var isAbsent = g.All(m => m.IsAbsent);
                var obtained = isAbsent ? 0 : g.Where(m => !m.IsAbsent).Sum(m => m.MarksObtained ?? 0);
                var grade = isAbsent ? "Absent" : ComputeGrade(obtained, data.TotalMaxMarks, data.DefaultGradeRanges);
                return (obtained, grade, isAbsent);
            })
            .OrderByDescending(x => x.obtained)
            .Select((x, i) => (x.obtained, x.grade, rank: i + 1))
            .ToList();

        var total = ranked.Count;
        var gradeOrder = new[] { "A+", "A", "B+", "B", "C+", "C", "D", "F", "Absent" };

        var rows = gradeOrder
            .Select(g =>
            {
                var group = ranked.Where(x => x.grade == g).ToList();
                var count = group.Count;
                if (count == 0) return null;
                var pct = total > 0 ? Math.Round((double)count / total * 100, 2) : 0;
                var minRank = group.Min(x => x.rank);
                var maxRank = group.Max(x => x.rank);
                var rankRange = minRank == maxRank ? minRank.ToString() : $"{minRank}–{maxRank}";
                return new Dictionary<string, string?>
                {
                    { "Grade", g },
                    { "StudentCount", count.ToString() },
                    { "Percentage", $"{pct}%" },
                    { "RankRange", rankRange }
                };
            })
            .Where(r => r is not null)
            .Select(r => r!)
            .ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    // ─── Homework reports ─────────────────────────────────────────────────────
}
