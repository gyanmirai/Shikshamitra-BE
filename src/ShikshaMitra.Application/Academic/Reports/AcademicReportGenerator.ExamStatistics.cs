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
    private async Task<AcademicReportPreviewDto> BuildGenderWiseGradeAnalysisAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Gender", Label = "Gender" },
            new() { Id = "StudentCount", Label = "Student Count" },
            new() { Id = "AverageMarks", Label = "Average Marks" },
            new() { Id = "HighestMarks", Label = "Highest Marks" },
            new() { Id = "LowestMarks", Label = "Lowest Marks" },
            new() { Id = "PassPercent", Label = "Pass %" },
            new() { Id = "GradeA", Label = "Grade A (≥80%)" },
            new() { Id = "GradeB", Label = "Grade B (60–79%)" },
            new() { Id = "GradeC", Label = "Grade C (40–59%)" },
            new() { Id = "GradeD", Label = "Grade D (30–39%)" },
            new() { Id = "GradeF", Label = "Grade F (<30%)" }
        };

        if (request.Filters.ExamId is null)
        {
            payload.TotalCount = 0;
            return payload;
        }

        var examId = request.Filters.ExamId.Value;

        // Load exam with subjects for total/passing marks
        var exam = await examRepository.FindAsync(examId);
        if (exam is null)
        {
            payload.TotalCount = 0;
            return payload;
        }

        var examSubjectQuery = await examRepository.WithDetailsAsync(e => e.ExamSubjects);
        var examWithSubjects = await asyncExecuter.FirstOrDefaultAsync(examSubjectQuery.Where(e => e.Id == examId));
        var examSubjects = examWithSubjects?.ExamSubjects ?? new List<ExamSubject>();
        var totalMaxMarks = examSubjects.Sum(s => s.TotalMarks ?? 0);
        var totalPassMarks = examSubjects.Sum(s => s.PassingMarks ?? 0);

        // Load exam marks filtered by exam, optionally by class/division
        var marksQuery = await GetExamMarksAsync(examId, request.Filters);
        var allMarks = await asyncExecuter.ToListAsync(marksQuery);

        if (!allMarks.Any())
        {
            payload.TotalCount = 0;
            return payload;
        }

        // Load students with gender info
        var studentIds = allMarks.Select(m => m.StudentId).Distinct().ToList();
        var studentQuery = await studentRepository.WithDetailsAsync(s => s.AdditionalDetail!);
        var students = await asyncExecuter.ToListAsync(studentQuery.Where(s => studentIds.Contains(s.Id)));
        var genderMap = students.ToDictionary(s => s.Id, s => s.AdditionalDetail?.Gender);

        // Aggregate total marks per student (sum across subjects, skip absent)
        var studentTotals = allMarks
            .GroupBy(m => m.StudentId)
            .Select(g =>
            {
                var isFullyAbsent = g.All(m => m.IsAbsent);
                var totalObtained = g.Where(m => !m.IsAbsent).Sum(m => m.MarksObtained ?? 0);
                var passed = !isFullyAbsent && totalPassMarks > 0 && totalObtained >= totalPassMarks;
                var gender = genderMap.GetValueOrDefault(g.Key);
                return (StudentId: g.Key, TotalObtained: totalObtained, IsAbsent: isFullyAbsent, Passed: passed, Gender: gender);
            })
            .ToList();

        string GetGradeLabel(double obtained, double maxMarks)
        {
            if (maxMarks <= 0) return "—";
            var pct = obtained / maxMarks * 100;
            return pct >= 80 ? "A" : pct >= 60 ? "B" : pct >= 40 ? "C" : pct >= 30 ? "D" : "F";
        }

        var genderGroups = new[] { (GenderEnum?)GenderEnum.Male, (GenderEnum?)GenderEnum.Female, null };
        var rows = new List<Dictionary<string, string?>>();

        foreach (var gender in genderGroups)
        {
            IEnumerable<(Guid StudentId, double TotalObtained, bool IsAbsent, bool Passed, GenderEnum? Gender)> group;
            string genderLabel;

            if (gender is null)
            {
                group = studentTotals.Where(s => s.Gender is null);
                genderLabel = "Unknown";
            }
            else
            {
                group = studentTotals.Where(s => s.Gender == gender);
                genderLabel = gender == GenderEnum.Male ? "Male" : "Female";
            }

            var list = group.ToList();
            if (!list.Any()) continue;

            var presentStudents = list.Where(s => !s.IsAbsent).ToList();
            var count = list.Count;
            var avg = presentStudents.Any() ? Math.Round(presentStudents.Average(s => s.TotalObtained), 2) : 0;
            var highest = presentStudents.Any() ? presentStudents.Max(s => s.TotalObtained) : 0;
            var lowest = presentStudents.Any() ? presentStudents.Min(s => s.TotalObtained) : 0;
            var passCount = list.Count(s => s.Passed);
            var passPct = count > 0 ? Math.Round((double)passCount / count * 100, 2) : 0;

            var gradeA = presentStudents.Count(s => GetGradeLabel(s.TotalObtained, totalMaxMarks) == "A");
            var gradeB = presentStudents.Count(s => GetGradeLabel(s.TotalObtained, totalMaxMarks) == "B");
            var gradeC = presentStudents.Count(s => GetGradeLabel(s.TotalObtained, totalMaxMarks) == "C");
            var gradeD = presentStudents.Count(s => GetGradeLabel(s.TotalObtained, totalMaxMarks) == "D");
            var gradeF = presentStudents.Count(s => GetGradeLabel(s.TotalObtained, totalMaxMarks) == "F")
                         + list.Count(s => s.IsAbsent);

            rows.Add(new Dictionary<string, string?>
            {
                { "Gender", genderLabel },
                { "StudentCount", count.ToString() },
                { "AverageMarks", avg.ToString("F2") },
                { "HighestMarks", highest.ToString("F2") },
                { "LowestMarks", lowest.ToString("F2") },
                { "PassPercent", $"{passPct}%" },
                { "GradeA", gradeA.ToString() },
                { "GradeB", gradeB.ToString() },
                { "GradeC", gradeC.ToString() },
                { "GradeD", gradeD.ToString() },
                { "GradeF", gradeF.ToString() }
            });
        }

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows
            ? rows
            : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildResultStatisticsReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "ClassName", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "TotalStudents", Label = "Total Students" },
            new() { Id = "Appeared", Label = "Appeared" },
            new() { Id = "Passed", Label = "Passed" },
            new() { Id = "Failed", Label = "Failed" },
            new() { Id = "Absent", Label = "Absent" },
            new() { Id = "HighestMarks", Label = "Highest Marks" },
            new() { Id = "LowestMarks", Label = "Lowest Marks" },
            new() { Id = "AverageMarks", Label = "Average Marks" },
            new() { Id = "PassPercentage", Label = "Pass %" }
        };

        if (request.Filters.ExamId is null)
        {
            payload.TotalCount = 0;
            return payload;
        }

        var examId = request.Filters.ExamId.Value;

        // Load exam subjects for pass/total marks
        var examSubjectQuery = await examRepository.WithDetailsAsync(e => e.ExamSubjects);
        var examWithSubjects = await asyncExecuter.FirstOrDefaultAsync(examSubjectQuery.Where(e => e.Id == examId));
        var examSubjects = examWithSubjects?.ExamSubjects ?? new List<ExamSubject>();
        var totalPassMarks = examSubjects.Sum(s => s.PassingMarks ?? 0);

        // Load all marks for this exam
        var marksQuery = await GetExamMarksAsync(examId, request.Filters);
        var allMarks = await asyncExecuter.ToListAsync(marksQuery);

        if (!allMarks.Any())
        {
            payload.TotalCount = 0;
            return payload;
        }

        // Load lookup maps
        var (standards, divisions, _, _, _, _) = await LoadLookupsAsync(includeStandards: true, includeDivisions: true);

        // Load students to resolve class/division names
        var studentIds = allMarks.Select(m => m.StudentId).Distinct().ToList();
        var studentQuery = await studentRepository.GetQueryableAsync();
        var studentsInExam = await asyncExecuter.ToListAsync(studentQuery.Where(s => studentIds.Contains(s.Id)));

        var studentStandardMap = studentsInExam.ToDictionary(s => s.Id, s => s.StandardId);
        var studentDivisionMap = studentsInExam.ToDictionary(s => s.Id, s => s.DivisionId);

        // Aggregate per student: total marks across subjects
        var studentTotals = allMarks
            .GroupBy(m => m.StudentId)
            .Select(g =>
            {
                var divisionId = g.First().DivisionId;
                var isFullyAbsent = g.All(m => m.IsAbsent);
                var totalObtained = g.Where(m => !m.IsAbsent).Sum(m => m.MarksObtained ?? 0);
                var passed = !isFullyAbsent && totalPassMarks > 0 && totalObtained >= totalPassMarks;
                var standardId = studentStandardMap.GetValueOrDefault(g.Key);
                return (StudentId: g.Key, DivisionId: divisionId, StandardId: standardId, TotalObtained: totalObtained, IsAbsent: isFullyAbsent, Passed: passed);
            })
            .ToList();

        // Group by class + division for the output rows
        var grouped = studentTotals
            .GroupBy(s => (s.StandardId, s.DivisionId))
            .OrderBy(g => standards.GetValueOrDefault(g.Key.StandardId ?? Guid.Empty, ""))
            .ThenBy(g => divisions.GetValueOrDefault(g.Key.DivisionId, ""))
            .ToList();

        var rows = new List<Dictionary<string, string?>>();
        foreach (var group in grouped)
        {
            var list = group.ToList();
            var total = list.Count;
            var absent = list.Count(s => s.IsAbsent);
            var appeared = total - absent;
            var passed = list.Count(s => s.Passed);
            var failed = appeared - passed;
            var presentList = list.Where(s => !s.IsAbsent).ToList();
            var highest = presentList.Any() ? presentList.Max(s => s.TotalObtained) : 0;
            var lowest = presentList.Any() ? presentList.Min(s => s.TotalObtained) : 0;
            var avg = presentList.Any() ? Math.Round(presentList.Average(s => s.TotalObtained), 2) : 0;
            var passPct = total > 0 ? Math.Round((double)passed / total * 100, 2) : 0;
            var className = standards.GetValueOrDefault(group.Key.StandardId ?? Guid.Empty, "—");
            var divisionName = divisions.GetValueOrDefault(group.Key.DivisionId, "—");

            rows.Add(new Dictionary<string, string?>
            {
                { "ClassName", className },
                { "Division", divisionName },
                { "TotalStudents", total.ToString() },
                { "Appeared", appeared.ToString() },
                { "Passed", passed.ToString() },
                { "Failed", failed.ToString() },
                { "Absent", absent.ToString() },
                { "HighestMarks", highest.ToString("F2") },
                { "LowestMarks", lowest.ToString("F2") },
                { "AverageMarks", avg.ToString("F2") },
                { "PassPercentage", $"{passPct}%" }
            });
        }

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows
            ? rows
            : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    // ─── Shared exam data helpers ─────────────────────────────────────────────

    private static string ComputeGrade(double obtained, double total, IReadOnlyCollection<GradeRange>? gradeRanges = null)
    {
        if (total <= 0) return "—";
        if (gradeRanges?.Any() == true)
        {
            var pct = obtained / total * 100;
            var match = gradeRanges
                .OrderByDescending(r => r.MinMarks)
                .FirstOrDefault(r => pct >= r.MinMarks && pct <= r.MaxMarks);
            if (match != null) return match.Grade;
        }
        var p = obtained / total * 100;
        return p >= 90 ? "A+" : p >= 80 ? "A" : p >= 70 ? "B+" : p >= 60 ? "B"
             : p >= 50 ? "C+" : p >= 40 ? "C" : p >= 33 ? "D" : "F";
    }

    private static string BuildStudentName(Student s)
    {
        var parts = new[] { s.FirstName, s.MiddleName, s.LastName }
            .Where(p => !string.IsNullOrWhiteSpace(p));
        return string.Join(" ", parts).Trim();
    }

    private static string GetRemarksFromGrade(string grade)
    {
        return grade switch
        {
            "A+" => "Excellent",
            "A" => "Very Good",
            "B+" => "Good",
            "B" => "Satisfactory",
            "C+" => "Fair",
            "C" => "Satisfactory",
            "D" => "Needs Improvement",
            "F" => "Unsatisfactory",
            _ => "—"
        };
    }
}
