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
    private record ExamReportData(
        List<ExamSubject> ExamSubjects,
        double TotalMaxMarks,
        double TotalPassMarks,
        List<ExamMark> Marks,
        Dictionary<Guid, Student> StudentMap,
        Dictionary<Guid, string> SubjectNames,
        Dictionary<Guid, HashSet<Guid>> ApplicableSubjectIdsByStudent,
        IReadOnlyCollection<GradeRange>? DefaultGradeRanges,
        IReadOnlyDictionary<Guid, ExamReportOutcome>? Outcomes = null);

    private async Task<IQueryable<ExamMark>> GetExamMarksAsync(Guid examId, AcademicReportFilterDto filters)
    {
        var query = (await examMarkRepository.GetQueryableAsync()).Where(m => m.ExamId == examId);
        if (filters.DivisionIds?.Any() == true)
            query = query.Where(m => filters.DivisionIds.Contains(m.DivisionId));

        if (filters.ClassIds?.Any() != true) return query;

        var studentIds = (await studentRepository.GetQueryableAsync())
            .Where(s => s.StandardId.HasValue && filters.ClassIds.Contains(s.StandardId.Value))
            .Select(s => s.Id);
        return query.Where(m => studentIds.Contains(m.StudentId));
    }

    private async Task<ExamReportData?> LoadExamReportDataAsync(Guid examId, AcademicReportFilterDto filters)
    {
        var examSubjectQuery = await examRepository.WithDetailsAsync(e => e.ExamSubjects);
        var examWithSubjects = await asyncExecuter.FirstOrDefaultAsync(examSubjectQuery.Where(e => e.Id == examId));
        if (examWithSubjects is null) return null;

        var examSubjects = examWithSubjects.ExamSubjects.ToList();
        var totalMaxMarks = examSubjects.Sum(s => s.TotalMarks ?? 0);
        var totalPassMarks = examSubjects.Sum(s => s.PassingMarks ?? 0);

        var marks = await asyncExecuter.ToListAsync(await GetExamMarksAsync(examId, filters));

        var studentIds = marks.Select(m => m.StudentId).Distinct().ToList();
        var studentQuery = await studentRepository.GetQueryableAsync();
        var studentList = await asyncExecuter.ToListAsync(studentQuery.Where(s => studentIds.Contains(s.Id)));

        var studentMap = studentList.ToDictionary(s => s.Id);
        var applicableSubjectIdsByStudent = await subjectApplicabilityResolver.ResolveAsync(
            examWithSubjects,
            studentList);

        var subjectIds = examSubjects.Select(s => s.SubjectId).ToList();
        var subjectQuery = await subjectRepository.GetQueryableAsync();
        var subjectList = await asyncExecuter.ToListAsync(subjectQuery.Where(s => subjectIds.Contains(s.Id)));
        var subjectNames = subjectList.ToDictionary(s => s.Id, s => s.Name);

        // Load default grading scale from the overall exam
        var defaultScaleId = examWithSubjects.GradingScaleId;
        IReadOnlyCollection<GradeRange>? defaultGradeRanges = null;
        if (defaultScaleId.HasValue)
        {
            var scaleQuery = await gradingScaleRepository.WithDetailsAsync(s => s.GradeRanges);
            var scale = await asyncExecuter.FirstOrDefaultAsync(scaleQuery.Where(s => s.Id == defaultScaleId.Value));
            defaultGradeRanges = scale?.GradeRanges?.ToList()?.AsReadOnly();
        }

        return new ExamReportData(
            examSubjects,
            totalMaxMarks,
            totalPassMarks,
            marks,
            studentMap,
            subjectNames,
            applicableSubjectIdsByStudent,
            defaultGradeRanges);
    }

    // ─── Standard Result Lists ────────────────────────────────────────────────

    private async Task<AcademicReportPreviewDto> BuildResultListAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "RollNo", Label = "Roll No" },
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "TotalMarks", Label = "Total Marks" },
            new() { Id = "ObtainedMarks", Label = "Obtained Marks" },
            new() { Id = "Percentage", Label = "Percentage" },
            new() { Id = "Grade", Label = "Grade" },
            new() { Id = "ResultStatus", Label = "Result Status" }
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
                    { "RollNo", student.RollNo?.ToString() ?? "—" },
                    { "StudentName", BuildStudentName(student) },
                    { "TotalMarks", outcome.Total.ToString("F0") },
                    { "ObtainedMarks", isAbsent ? "Absent" : obtained.ToString("F2") },
                    { "Percentage", isAbsent ? "—" : $"{pct}%" },
                    { "Grade", grade },
                    { "ResultStatus", status }
                };
            })
            .OrderBy(r => r["RollNo"])
            .ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildGradewiseResultListAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "RollNo", Label = "Roll No" },
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "Percentage", Label = "Percentage" },
            new() { Id = "Grade", Label = "Grade" },
            new() { Id = "Rank", Label = "Rank" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var studentResults = data.Marks
            .GroupBy(m => m.StudentId)
            .Where(g => data.StudentMap.ContainsKey(g.Key))
            .Select(g =>
            {
                var student = data.StudentMap[g.Key];
                var isAbsent = g.All(m => m.IsAbsent);
                var obtained = g.Where(m => !m.IsAbsent).Sum(m => m.MarksObtained ?? 0);
                var pct = data.TotalMaxMarks > 0 ? Math.Round(obtained / data.TotalMaxMarks * 100, 2) : 0;
                var grade = isAbsent ? "—" : ComputeGrade(obtained, data.TotalMaxMarks, data.DefaultGradeRanges);
                return (student, pct, grade);
            })
            .OrderByDescending(x => x.pct)
            .ToList();

        // Filter to requested grade
        var targetGrade = request.Filters.Grade;
        var filtered = string.IsNullOrWhiteSpace(targetGrade)
            ? studentResults
            : studentResults.Where(x => x.grade.Equals(targetGrade, StringComparison.OrdinalIgnoreCase)).ToList();

        var rows = filtered.Select((x, i) => new Dictionary<string, string?>
        {
            { "RollNo", x.student.RollNo?.ToString() ?? "—" },
            { "StudentName", BuildStudentName(x.student) },
            { "Percentage", $"{x.pct}%" },
            { "Grade", x.grade },
            { "Rank", (i + 1).ToString() }
        }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildMarksRangeResultListAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "Marks", Label = "Marks" },
            new() { Id = "Percentage", Label = "Percentage" },
            new() { Id = "Grade", Label = "Grade" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var min = request.Filters.MinMarks ?? 0;
        var max = request.Filters.MaxMarks ?? double.MaxValue;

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
                return (student, obtained, pct, grade, isAbsent);
            })
            .Where(x => !x.isAbsent && x.obtained >= min && x.obtained <= max)
            .OrderByDescending(x => x.obtained)
            .Select(x => new Dictionary<string, string?>
            {
                { "StudentName", BuildStudentName(x.student) },
                { "Marks", x.obtained.ToString("F2") },
                { "Percentage", $"{x.pct}%" },
                { "Grade", x.grade }
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildSubjectwiseMarksReportAsync(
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
            new() { Id = "MaximumMarks", Label = "Maximum Marks" },
            new() { Id = "Grade", Label = "Grade" }
        };

        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        var subjectMaxMap = data.ExamSubjects.ToDictionary(es => es.SubjectId, es => es.TotalMarks ?? 0);

        // Filter by subject if requested
        var marksToUse = data.Marks.AsEnumerable();
        if (request.Filters.SubjectIds?.Any() == true)
            marksToUse = marksToUse.Where(m => request.Filters.SubjectIds.Contains(m.SubjectId));

        // Pre-compute per-student totals for the "Total Marks" column
        var studentTotals = data.Marks
            .GroupBy(m => m.StudentId)
            .ToDictionary(g => g.Key, g => g.Where(m => !m.IsAbsent).Sum(m => m.MarksObtained ?? 0));

        var rows = marksToUse
            .Where(m => data.StudentMap.ContainsKey(m.StudentId))
            .OrderBy(m => data.StudentMap[m.StudentId].RollNo)
            .ThenBy(m => data.SubjectNames.GetValueOrDefault(m.SubjectId, ""))
            .Select(m =>
            {
                var student = data.StudentMap[m.StudentId];
                var subjectName = data.SubjectNames.GetValueOrDefault(m.SubjectId, "—");
                var maxForSubject = subjectMaxMap.GetValueOrDefault(m.SubjectId, 0);
                var studentTotal = studentTotals.GetValueOrDefault(m.StudentId, 0);
                var obtained = m.IsAbsent ? 0 : (m.MarksObtained ?? 0);
                var grade = m.IsAbsent ? "—" : ComputeGrade(obtained, maxForSubject, data.DefaultGradeRanges);
                return new Dictionary<string, string?>
                {
                    { "StudentName", BuildStudentName(student) },
                    { "Subject", subjectName },
                    { "TotalMarks", studentTotal.ToString("F2") },
                    { "ObtainedMarks", m.IsAbsent ? "Absent" : obtained.ToString("F2") },
                    { "MaximumMarks", maxForSubject.ToString("F0") },
                    { "Grade", grade }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildDetailedResultSheetAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows,
        ExamReportData? preloadedData = null)
    {
        if (request.Filters.ExamId is null) { payload.TotalCount = 0; return payload; }
        var data = preloadedData ?? await LoadExamReportDataAsync(request.Filters.ExamId.Value, request.Filters);
        if (data is null || !data.Marks.Any()) { payload.TotalCount = 0; return payload; }

        // Dynamic pivot columns: Roll No, Student Name, [SubjectName...], Total, Percentage, Grade
        var orderedSubjects = data.ExamSubjects
            .Select(es => (es.SubjectId, Name: data.SubjectNames.GetValueOrDefault(es.SubjectId, "—")))
            .OrderBy(x => x.Name)
            .ToList();

        var columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "RollNo", Label = "Roll No" },
            new() { Id = "StudentName", Label = "Student Name" }
        };
        foreach (var (subjectId, name) in orderedSubjects)
            columns.Add(new() { Id = $"subj_{subjectId}", Label = name });
        columns.Add(new() { Id = "Total", Label = "Total" });
        columns.Add(new() { Id = "Percentage", Label = "Percentage" });
        columns.Add(new() { Id = "Grade", Label = "Grade" });
        columns.Add(new() { Id = "Status", Label = "Status" });
        payload.Columns = columns;

        // Index marks by (StudentId, SubjectId)
        var markIndex = data.Marks
            .GroupBy(m => (m.StudentId, m.SubjectId))
            .ToDictionary(g => g.Key, g => g.First());

        var rows = data.StudentMap.Values
            .OrderBy(s => s.RollNo)
            .Select(student =>
            {
                var applicableSubjectIds = data.ApplicableSubjectIdsByStudent[student.Id];
                var applicableExamSubjects = data.ExamSubjects
                    .Where(subject => applicableSubjectIds.Contains(subject.SubjectId))
                    .ToList();
                var studentTotalMaxMarks = applicableExamSubjects.Sum(subject => subject.TotalMarks ?? 0);
                var addressParts = new[] { student.ContactDetail?.Address1, student.ContactDetail?.Address2, student.ContactDetail?.City, student.ContactDetail?.Pincode }
                    .Where(p => !string.IsNullOrWhiteSpace(p));
                var address = addressParts.Any() ? string.Join(", ", addressParts) : "—";

                var row = new Dictionary<string, string?>
                {
                    { "StudentId", student.Id.ToString() },
                    { "RollNo", student.RollNo?.ToString() ?? "—" },
                    { "StudentName", BuildStudentName(student) },
                    { "GrNo", student.GrNo?.ToString() ?? "—" },
                    { "AdmissionNo", student.GrNo?.ToString() ?? "—" },
                    { "FatherName", student.FamilyDetail?.FatherDetails?.FullName ?? "—" },
                    { "MotherName", student.FamilyDetail?.MotherDetails?.FullName ?? "—" },
                    { "DateOfBirth", student.AdditionalDetail?.DateOfBirth?.ToString("dd MMM yyyy") ?? "—" },
                    { "ContactNo", student.ContactDetail?.PrimaryContactNo ?? "—" },
                    { "Email", student.ContactDetail?.Email ?? "—" },
                    { "Address", address },
                    { "Session", student.AcademicYear?.Name ?? "—" },
                    { "TotalMaxMarks", studentTotalMaxMarks.ToString("F2") }
                };

                double total = 0;
                var hasFailedSubject = false;
                foreach (var (subjectId, _) in orderedSubjects)
                {
                    if (!applicableSubjectIds.Contains(subjectId))
                    {
                        row[$"subj_{subjectId}"] = "—";
                        row[$"subj_{subjectId}_Max"] = "—";
                        row[$"subj_{subjectId}_Grade"] = "—";
                        row[$"subj_{subjectId}_Remarks"] = "Not applicable";
                        continue;
                    }

                    markIndex.TryGetValue((student.Id, subjectId), out var mark);
                    var val = mark is null ? "—" : mark.IsAbsent ? "Ab" : (mark.MarksObtained ?? 0).ToString("F2");
                    if (mark is { IsAbsent: false })
                        total += mark.MarksObtained ?? 0;
                    row[$"subj_{subjectId}"] = val;

                    var examSubject = data.ExamSubjects.FirstOrDefault(es => es.SubjectId == subjectId);
                    var maxMarks = examSubject?.TotalMarks ?? 100;
                    var passingMarks = examSubject?.PassingMarks ?? (maxMarks * 0.33);
                    row[$"subj_{subjectId}_Max"] = maxMarks.ToString("F2");

                    if (mark is { IsAbsent: false } && mark.MarksObtained.HasValue)
                    {
                        var subjectGrade = ComputeGrade(mark.MarksObtained.Value, maxMarks, data.DefaultGradeRanges);
                        row[$"subj_{subjectId}_Grade"] = subjectGrade;
                        row[$"subj_{subjectId}_Remarks"] = GetRemarksFromGrade(subjectGrade);
                        if (mark.MarksObtained.Value < passingMarks)
                            hasFailedSubject = true;
                    }
                    else
                    {
                        hasFailedSubject = true;
                        row[$"subj_{subjectId}_Grade"] = "—";
                        row[$"subj_{subjectId}_Remarks"] = mark is { IsAbsent: true } ? "Absent" : "—";
                    }
                }

                var pct = studentTotalMaxMarks > 0 ? Math.Round(total / studentTotalMaxMarks * 100, 2) : 0;
                row["Total"] = total.ToString("F2");
                row["Percentage"] = $"{pct}%";
                row["Grade"] = ComputeGrade(total, studentTotalMaxMarks, data.DefaultGradeRanges);
                row["Status"] = hasFailedSubject ? "Failed" : "Passed";
                return row;
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }
}
