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
    private async Task<AcademicReportPreviewDto> BuildExamSummaryReportAsync(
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
            new() { Id = "HighestMarks", Label = "Highest Marks" },
            new() { Id = "LowestMarks", Label = "Lowest Marks" },
            new() { Id = "AverageMarks", Label = "Average Marks" },
            new() { Id = "PassPercentage", Label = "Pass Percentage" }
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
                return (isAbsent, obtained, passed);
            }).ToList();

        var total = studentTotals.Count;
        var absent = studentTotals.Count(s => s.isAbsent);
        var appeared = total - absent;
        var passed = studentTotals.Count(s => s.passed);
        var failed = appeared - passed;
        var presentList = studentTotals.Where(s => !s.isAbsent).Select(s => s.obtained).ToList();
        var highest = presentList.Any() ? presentList.Max() : 0;
        var lowest = presentList.Any() ? presentList.Min() : 0;
        var avg = presentList.Any() ? Math.Round(presentList.Average(), 2) : 0;
        var passPct = total > 0 ? Math.Round((double)passed / total * 100, 2) : 0;

        var rows = new List<Dictionary<string, string?>>
        {
            new()
            {
                { "TotalStudents", total.ToString() },
                { "Appeared", appeared.ToString() },
                { "Passed", passed.ToString() },
                { "Failed", failed.ToString() },
                { "HighestMarks", highest.ToString("F2") },
                { "LowestMarks", lowest.ToString("F2") },
                { "AverageMarks", avg.ToString("F2") },
                { "PassPercentage", $"{passPct}%" }
            }
        };

        payload.TotalCount = 1;
        payload.Page = 1;
        payload.PageSize = 1;
        payload.Rows = rows;
        return payload;
    }

    // ─── Subject Performance & Analysis ─────────────────────────────────────

    private async Task<AcademicReportPreviewDto> BuildAverageSubjectMarkAnalysisAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "TotalStudents", Label = "Total Students" },
            new() { Id = "TotalMarks", Label = "Total Marks" },
            new() { Id = "HighestMarks", Label = "Highest Marks" },
            new() { Id = "LowestMarks", Label = "Lowest Marks" },
            new() { Id = "AverageMarks", Label = "Average Marks" },
            new() { Id = "PassPercentage", Label = "Pass %" },
            new() { Id = "FailPercentage", Label = "Fail %" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var subjectPassMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.PassingMarks ?? 0);
        var subjectMaxMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.TotalMarks ?? 0);

        var marksToUse = data.Marks.Where(m => !m.IsAbsent).AsEnumerable();
        if (request.Filters.SubjectIds?.Any() == true)
            marksToUse = marksToUse.Where(m => request.Filters.SubjectIds.Contains(m.SubjectId));

        var rows = marksToUse
            .GroupBy(m => m.SubjectId)
            .OrderBy(g => data.SubjectNames.GetValueOrDefault(g.Key, ""))
            .Select(g =>
            {
                var subjectName = data.SubjectNames.GetValueOrDefault(g.Key, "—");
                var maxMarks = subjectMaxMap.GetValueOrDefault(g.Key, 0);
                var passMarks = subjectPassMap.GetValueOrDefault(g.Key, 0);
                var marksList = g.Select(m => m.MarksObtained ?? 0).ToList();
                var count = marksList.Count;
                var highest = marksList.Max();
                var lowest = marksList.Min();
                var avg = Math.Round(marksList.Average(), 2);
                var passed = marksList.Count(v => v >= passMarks);
                var failed = count - passed;
                var passPct = count > 0 ? Math.Round((double)passed / count * 100, 2) : 0;
                var failPct = count > 0 ? Math.Round((double)failed / count * 100, 2) : 0;
                return new Dictionary<string, string?>
                {
                    { "Subject", subjectName },
                    { "TotalStudents", count.ToString() },
                    { "TotalMarks", maxMarks.ToString("F0") },
                    { "HighestMarks", highest.ToString("F2") },
                    { "LowestMarks", lowest.ToString("F2") },
                    { "AverageMarks", avg.ToString("F2") },
                    { "PassPercentage", $"{passPct}%" },
                    { "FailPercentage", $"{failPct}%" }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildSubjectAverageClassMarkAnalysisAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "ClassName", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "TotalMarks", Label = "Total Marks" },
            new() { Id = "AverageMarks", Label = "Average Marks" },
            new() { Id = "HighestMarks", Label = "Highest Marks" },
            new() { Id = "LowestMarks", Label = "Lowest Marks" },
            new() { Id = "PassPercentage", Label = "Pass Percentage" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var examQuery = await examRepository.WithDetailsAsync(e => e.ExamSubjects);
        var exam = await asyncExecuter.FirstOrDefaultAsync(examQuery.Where(e => e.Id == request.Filters.ExamId.Value));
        var (standards, divisions, _, _, _, _) = await LoadLookupsAsync(includeStandards: true, includeDivisions: true);
        var className = exam is not null ? standards.GetValueOrDefault(exam.StandardId, "—") : "—";

        var subjectPassMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.PassingMarks ?? 0);
        var subjectMaxMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.TotalMarks ?? 0);

        var marksToUse = data.Marks.Where(m => !m.IsAbsent).AsEnumerable();
        if (request.Filters.SubjectIds?.Any() == true)
            marksToUse = marksToUse.Where(m => request.Filters.SubjectIds.Contains(m.SubjectId));

        var rows = marksToUse
            .GroupBy(m => (m.DivisionId, m.SubjectId))
            .OrderBy(g => divisions.GetValueOrDefault(g.Key.DivisionId, ""))
            .ThenBy(g => data.SubjectNames.GetValueOrDefault(g.Key.SubjectId, ""))
            .Select(g =>
            {
                var divisionName = divisions.GetValueOrDefault(g.Key.DivisionId, "—");
                var subjectName = data.SubjectNames.GetValueOrDefault(g.Key.SubjectId, "—");
                var maxMarks = subjectMaxMap.GetValueOrDefault(g.Key.SubjectId, 0);
                var passMarks = subjectPassMap.GetValueOrDefault(g.Key.SubjectId, 0);
                var marksList = g.Select(m => m.MarksObtained ?? 0).ToList();
                var count = marksList.Count;
                var avg = Math.Round(marksList.Average(), 2);
                var highest = marksList.Max();
                var lowest = marksList.Min();
                var passed = marksList.Count(v => v >= passMarks);
                var passPct = count > 0 ? Math.Round((double)passed / count * 100, 2) : 0;
                return new Dictionary<string, string?>
                {
                    { "ClassName", className },
                    { "Division", divisionName },
                    { "Subject", subjectName },
                    { "TotalMarks", maxMarks.ToString("F0") },
                    { "AverageMarks", avg.ToString("F2") },
                    { "HighestMarks", highest.ToString("F2") },
                    { "LowestMarks", lowest.ToString("F2") },
                    { "PassPercentage", $"{passPct}%" }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildStudentGradeAnalysisSubjectWiseAsync(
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
            new() { Id = "TotalMarks", Label = "Total Marks" },
            new() { Id = "HighestMarks", Label = "Highest Marks" },
            new() { Id = "LowestMarks", Label = "Lowest Marks" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var subjectMaxMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.TotalMarks ?? 0);

        var marksToUse = data.Marks.Where(m => !m.IsAbsent).AsEnumerable();
        if (request.Filters.SubjectIds?.Any() == true)
            marksToUse = marksToUse.Where(m => request.Filters.SubjectIds.Contains(m.SubjectId));

        var marksWithGrade = marksToUse.Select(m =>
        {
            var maxMarks = subjectMaxMap.GetValueOrDefault(m.SubjectId, 0);
            var obtained = m.MarksObtained ?? 0;
            return (obtained, grade: ComputeGrade(obtained, maxMarks, data.DefaultGradeRanges), maxMarks);
        }).ToList();

        var total = marksWithGrade.Count;
        if (total == 0) { payload.TotalCount = 0; return payload; }

        var gradeOrder = new[] { "A+", "A", "B+", "B", "C+", "C", "D", "F" };
        var rows = gradeOrder
            .Select(g =>
            {
                var group = marksWithGrade.Where(x => x.grade == g).ToList();
                if (group.Count == 0) return null;
                var pct = Math.Round((double)group.Count / total * 100, 2);
                var maxMarks = group.First().maxMarks;
                return new Dictionary<string, string?>
                {
                    { "Grade", g },
                    { "StudentCount", group.Count.ToString() },
                    { "Percentage", $"{pct}%" },
                    { "TotalMarks", maxMarks.ToString("F0") },
                    { "HighestMarks", group.Max(x => x.obtained).ToString("F2") },
                    { "LowestMarks", group.Min(x => x.obtained).ToString("F2") }
                };
            })
            .Where(r => r is not null).Select(r => r!).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildSubjectWiseGradeListAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "Marks", Label = "Marks" },
            new() { Id = "Grade", Label = "Grade" },
            new() { Id = "ResultStatus", Label = "Result Status" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var subjectPassMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.PassingMarks ?? 0);
        var subjectMaxMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.TotalMarks ?? 0);
        var targetGrade = request.Filters.Grade;

        var marksToUse = data.Marks
            .Where(m => data.StudentMap.ContainsKey(m.StudentId) && !m.IsAbsent)
            .AsEnumerable();
        if (request.Filters.SubjectIds?.Any() == true)
            marksToUse = marksToUse.Where(m => request.Filters.SubjectIds.Contains(m.SubjectId));

        var rows = marksToUse
            .Select(m =>
            {
                var student = data.StudentMap[m.StudentId];
                var subjectName = data.SubjectNames.GetValueOrDefault(m.SubjectId, "—");
                var maxMarks = subjectMaxMap.GetValueOrDefault(m.SubjectId, 0);
                var passMarks = subjectPassMap.GetValueOrDefault(m.SubjectId, 0);
                var obtained = m.MarksObtained ?? 0;
                var grade = ComputeGrade(obtained, maxMarks, data.DefaultGradeRanges);
                var status = obtained >= passMarks ? "Pass" : "Fail";
                return (student, subjectName, obtained, grade, status);
            })
            .Where(x => string.IsNullOrWhiteSpace(targetGrade) || x.grade.Equals(targetGrade, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => BuildStudentName(x.student))
            .ThenBy(x => x.subjectName)
            .Select(x => new Dictionary<string, string?>
            {
                { "StudentName", BuildStudentName(x.student) },
                { "Subject", x.subjectName },
                { "Marks", x.obtained.ToString("F2") },
                { "Grade", x.grade },
                { "ResultStatus", x.status }
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildResultListPassFailAnalysisSubjectWiseAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "TotalStudents", Label = "Total Students" },
            new() { Id = "Passed", Label = "Passed" },
            new() { Id = "Failed", Label = "Failed" },
            new() { Id = "PassPercentage", Label = "Pass %" },
            new() { Id = "FailPercentage", Label = "Fail %" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var subjectPassMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.PassingMarks ?? 0);

        var marksToUse = data.Marks.Where(m => !m.IsAbsent).AsEnumerable();
        if (request.Filters.SubjectIds?.Any() == true)
            marksToUse = marksToUse.Where(m => request.Filters.SubjectIds.Contains(m.SubjectId));

        var rows = marksToUse
            .GroupBy(m => m.SubjectId)
            .OrderBy(g => data.SubjectNames.GetValueOrDefault(g.Key, ""))
            .Select(g =>
            {
                var subjectName = data.SubjectNames.GetValueOrDefault(g.Key, "—");
                var passMarks = subjectPassMap.GetValueOrDefault(g.Key, 0);
                var marksList = g.ToList();
                var total = marksList.Count;
                var passed = marksList.Count(m => (m.MarksObtained ?? 0) >= passMarks);
                var failed = total - passed;
                var passPct = total > 0 ? Math.Round((double)passed / total * 100, 2) : 0;
                var failPct = total > 0 ? Math.Round((double)failed / total * 100, 2) : 0;
                return new Dictionary<string, string?>
                {
                    { "Subject", subjectName },
                    { "TotalStudents", total.ToString() },
                    { "Passed", passed.ToString() },
                    { "Failed", failed.ToString() },
                    { "PassPercentage", $"{passPct}%" },
                    { "FailPercentage", $"{failPct}%" }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildResultListSubjectGradeAnalysisAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        // Columns: Subject + one column per grade label
        var gradeLabels = new[] { "A+", "A", "B+", "B", "C+", "C", "D", "F" };
        payload.Columns = new List<AcademicReportColumnDto> { new() { Id = "Subject", Label = "Subject" } };
        foreach (var g in gradeLabels)
            payload.Columns.Add(new() { Id = $"Grade_{g.Replace("+", "Plus")}", Label = g });

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var subjectMaxMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.TotalMarks ?? 0);

        var marksToUse = data.Marks.Where(m => !m.IsAbsent).AsEnumerable();
        if (request.Filters.SubjectIds?.Any() == true)
            marksToUse = marksToUse.Where(m => request.Filters.SubjectIds.Contains(m.SubjectId));

        var rows = marksToUse
            .GroupBy(m => m.SubjectId)
            .OrderBy(g => data.SubjectNames.GetValueOrDefault(g.Key, ""))
            .Select(g =>
            {
                var subjectName = data.SubjectNames.GetValueOrDefault(g.Key, "—");
                var maxMarks = subjectMaxMap.GetValueOrDefault(g.Key, 0);
                var gradeCounts = g
                    .GroupBy(m => ComputeGrade(m.MarksObtained ?? 0, maxMarks, data.DefaultGradeRanges))
                    .ToDictionary(x => x.Key, x => x.Count());

                var row = new Dictionary<string, string?> { { "Subject", subjectName } };
                foreach (var gl in gradeLabels)
                    row[$"Grade_{gl.Replace("+", "Plus")}"] = gradeCounts.GetValueOrDefault(gl, 0).ToString();
                return row;
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }
}
