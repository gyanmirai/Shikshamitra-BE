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
    private async Task<AcademicReportPreviewDto> BuildResultListWithSubjectAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "RollNo", Label = "Roll No" },
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "Marks", Label = "Marks" },
            new() { Id = "Grade", Label = "Grade" },
            new() { Id = "Result", Label = "Result" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var subjectPassMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.PassingMarks ?? 0);
        var subjectMaxMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.TotalMarks ?? 0);

        var rows = data.Marks
            .Where(m => data.StudentMap.ContainsKey(m.StudentId))
            .OrderBy(m => data.StudentMap[m.StudentId].RollNo)
            .ThenBy(m => data.SubjectNames.GetValueOrDefault(m.SubjectId, ""))
            .Select(m =>
            {
                var student = data.StudentMap[m.StudentId];
                var subjectName = data.SubjectNames.GetValueOrDefault(m.SubjectId, "—");
                var maxMarks = subjectMaxMap.GetValueOrDefault(m.SubjectId, 0);
                var passMarks = subjectPassMap.GetValueOrDefault(m.SubjectId, 0);
                var obtained = m.IsAbsent ? 0 : (m.MarksObtained ?? 0);
                var grade = m.IsAbsent ? "—" : ComputeGrade(obtained, maxMarks, data.DefaultGradeRanges);
                var result = m.IsAbsent ? "Absent" : obtained >= passMarks ? "Pass" : "Fail";
                return new Dictionary<string, string?>
                {
                    { "RollNo", student.RollNo?.ToString() ?? "—" },
                    { "StudentName", BuildStudentName(student) },
                    { "Subject", subjectName },
                    { "Marks", m.IsAbsent ? "Absent" : obtained.ToString("F2") },
                    { "Grade", grade },
                    { "Result", result }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildResultListWithSubjectFailedDetailsAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "RollNo", Label = "Roll No" },
            new() { Id = "FailedSubject", Label = "Failed Subject" },
            new() { Id = "TotalMarks", Label = "Total Marks" },
            new() { Id = "ObtainedMarks", Label = "Obtained Marks" },
            new() { Id = "PassingMarks", Label = "Passing Marks" },
            new() { Id = "DeficitMarks", Label = "Deficit Marks" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var subjectPassMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.PassingMarks ?? 0);
        var subjectMaxMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.TotalMarks ?? 0);

        var rows = data.Marks
            .Where(m => data.StudentMap.ContainsKey(m.StudentId) && !m.IsAbsent)
            .Select(m =>
            {
                var student = data.StudentMap[m.StudentId];
                var subjectName = data.SubjectNames.GetValueOrDefault(m.SubjectId, "—");
                var maxMarks = subjectMaxMap.GetValueOrDefault(m.SubjectId, 0);
                var passMarks = subjectPassMap.GetValueOrDefault(m.SubjectId, 0);
                var obtained = m.MarksObtained ?? 0;
                var deficit = Math.Max(0, passMarks - obtained);
                return (student, subjectName, maxMarks, obtained, passMarks, deficit, isFail: obtained < passMarks);
            })
            .Where(x => x.isFail)
            .OrderBy(x => BuildStudentName(x.student))
            .ThenBy(x => x.subjectName)
            .Select(x => new Dictionary<string, string?>
            {
                { "StudentName", BuildStudentName(x.student) },
                { "RollNo", x.student.RollNo?.ToString() ?? "—" },
                { "FailedSubject", x.subjectName },
                { "TotalMarks", x.maxMarks.ToString("F0") },
                { "ObtainedMarks", x.obtained.ToString("F2") },
                { "PassingMarks", x.passMarks.ToString("F0") },
                { "DeficitMarks", x.deficit.ToString("F2") }
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildResultListWithSubjectGradeAsync(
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
            new() { Id = "Rank", Label = "Rank" },
            new() { Id = "ResultStatus", Label = "Result Status" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var subjectPassMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.PassingMarks ?? 0);
        var subjectMaxMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.TotalMarks ?? 0);

        var marksToUse = data.Marks.Where(m => !m.IsAbsent && data.StudentMap.ContainsKey(m.StudentId)).AsEnumerable();
        if (request.Filters.SubjectIds?.Any() == true)
            marksToUse = marksToUse.Where(m => request.Filters.SubjectIds.Contains(m.SubjectId));

        // Per-subject rank
        var subjectRankMap = marksToUse
            .GroupBy(m => m.SubjectId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(m => m.MarksObtained ?? 0)
                    .Select((m, i) => (m.StudentId, Rank: i + 1))
                    .ToDictionary(x => x.StudentId, x => x.Rank));

        var rows = marksToUse
            .OrderBy(m => data.SubjectNames.GetValueOrDefault(m.SubjectId, ""))
            .ThenByDescending(m => m.MarksObtained ?? 0)
            .Select(m =>
            {
                var student = data.StudentMap[m.StudentId];
                var subjectName = data.SubjectNames.GetValueOrDefault(m.SubjectId, "—");
                var maxMarks = subjectMaxMap.GetValueOrDefault(m.SubjectId, 0);
                var passMarks = subjectPassMap.GetValueOrDefault(m.SubjectId, 0);
                var obtained = m.MarksObtained ?? 0;
                var grade = ComputeGrade(obtained, maxMarks, data.DefaultGradeRanges);
                var status = obtained >= passMarks ? "Pass" : "Fail";
                var rank = subjectRankMap.TryGetValue(m.SubjectId, out var rm) && rm.TryGetValue(m.StudentId, out var r)
                    ? r.ToString() : "—";
                return new Dictionary<string, string?>
                {
                    { "StudentName", BuildStudentName(student) },
                    { "Subject", subjectName },
                    { "Marks", obtained.ToString("F2") },
                    { "Grade", grade },
                    { "Rank", rank },
                    { "ResultStatus", status }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildResultListWithSubjectSmallAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "TotalMarks", Label = "Total Marks" },
            new() { Id = "ObtainMarks", Label = "Obtain Marks" },
            new() { Id = "Percentage", Label = "Percentage" },
            new() { Id = "Grade", Label = "Grade" },
            new() { Id = "Result", Label = "Result" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var outcomes = data.Outcomes ?? await LoadExamOutcomesAsync(request.Filters.ExamId.Value, data);
        var rows = data.Marks
            .GroupBy(m => m.StudentId)
            .Where(g => data.StudentMap.ContainsKey(g.Key))
            .Select(g =>
            {
                var student = data.StudentMap[g.Key];
                var outcome = outcomes[g.Key];
                var isAbsent = outcome.Status == ExamStudentResultStatus.Absent;
                var obtained = outcome.Obtained;
                var pct = outcome.Percentage;
                var grade = isAbsent ? "—" : outcome.Grade;
                var status = outcome.Status.ToString();
                return new Dictionary<string, string?>
                {
                    { "StudentName", BuildStudentName(student) },
                    { "TotalMarks", outcome.Total.ToString("F0") },
                    { "ObtainMarks", isAbsent ? "Absent" : obtained.ToString("F2") },
                    { "Percentage", isAbsent ? "—" : $"{pct}%" },
                    { "Grade", grade },
                    { "Result", status }
                };
            })
            .OrderBy(r => r["StudentName"])
            .ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildResultListWithSubjectWithGraceAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        // Grace Marks not in data model → shown as "—"; Final Marks = Obtained Marks
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "ObtainedMarks", Label = "Obtained Marks" },
            new() { Id = "TotalMarks", Label = "Total Marks" },
            new() { Id = "GraceMarks", Label = "Grace Marks" },
            new() { Id = "FinalMarks", Label = "Final Marks" },
            new() { Id = "FinalGrade", Label = "Final Grade" },
            new() { Id = "Status", Label = "Status" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var subjectPassMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.PassingMarks ?? 0);
        var subjectMaxMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.TotalMarks ?? 0);

        var marksToUse = data.Marks.Where(m => !m.IsAbsent && data.StudentMap.ContainsKey(m.StudentId)).AsEnumerable();
        if (request.Filters.SubjectIds?.Any() == true)
            marksToUse = marksToUse.Where(m => request.Filters.SubjectIds.Contains(m.SubjectId));

        var rows = marksToUse
            .OrderBy(m => BuildStudentName(data.StudentMap[m.StudentId]))
            .ThenBy(m => data.SubjectNames.GetValueOrDefault(m.SubjectId, ""))
            .Select(m =>
            {
                var student = data.StudentMap[m.StudentId];
                var subjectName = data.SubjectNames.GetValueOrDefault(m.SubjectId, "—");
                var maxMarks = subjectMaxMap.GetValueOrDefault(m.SubjectId, 0);
                var passMarks = subjectPassMap.GetValueOrDefault(m.SubjectId, 0);
                var obtained = m.MarksObtained ?? 0;
                var grade = ComputeGrade(obtained, maxMarks, data.DefaultGradeRanges);
                var status = obtained >= passMarks ? "Pass" : "Fail";
                return new Dictionary<string, string?>
                {
                    { "StudentName", BuildStudentName(student) },
                    { "Subject", subjectName },
                    { "ObtainedMarks", obtained.ToString("F2") },
                    { "TotalMarks", maxMarks.ToString("F0") },
                    { "GraceMarks", "—" },        // not in data model
                    { "FinalMarks", obtained.ToString("F2") },
                    { "FinalGrade", grade },
                    { "Status", status }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    // ─── Student-Wise Full Result ─────────────────────────────────────────────

    // ─── Student Ranking / Bright-Weak ───────────────────────────────────────
}
