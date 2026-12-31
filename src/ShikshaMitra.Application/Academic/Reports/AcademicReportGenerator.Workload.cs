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
    private static string ComputeLoadStatus(double avgPerWeek, double lowThreshold, double highThreshold)
        => avgPerWeek <= lowThreshold ? "Low" : avgPerWeek <= highThreshold ? "Medium" : "High";

    private async Task<AcademicReportPreviewDto> BuildHomeworkLoadAnalysisReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "HomeworkCount", Label = "Homework Count" },
            new() { Id = "TotalQuestionsTasks", Label = "Total Questions/Tasks" },
            new() { Id = "AvgHomeworkPerWeek", Label = "Average Homework Per Week" },
            new() { Id = "AvgCompletionRate", Label = "Average Completion Rate" },
            new() { Id = "LoadStatus", Label = "Load Status" }
        };

        var (homeworks, subjects, standards, divisions, _, submissions) =
            await LoadHomeworkContextAsync(request.Filters);

        if (!homeworks.Any()) { payload.TotalCount = 0; return payload; }

        var submissionsByHw = submissions
            .GroupBy(s => s.HomeworkAssignmentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Determine week span for per-week rate
        double spanWeeks;
        if (request.Filters.FromDate.HasValue && request.Filters.ToDate.HasValue)
        {
            spanWeeks = Math.Max(1, (request.Filters.ToDate.Value - request.Filters.FromDate.Value).TotalDays / 7);
        }
        else
        {
            var earliest = homeworks.Min(h => h.CreationTime);
            var latest = homeworks.Max(h => h.CreationTime);
            spanWeeks = Math.Max(1, (latest - earliest).TotalDays / 7);
        }

        // Expand homeworks to (standardId, divisionId, subjectId) rows
        var expanded = homeworks.SelectMany(hw =>
            GetHomeworkSchedules(hw).Select(s => (hw, divId: s.DivisionId))).ToList();

        var rows = expanded
            .GroupBy(x => (x.hw.StandardId, x.divId, x.hw.SubjectId))
            .OrderBy(g => standards.GetValueOrDefault(g.Key.StandardId, ""))
            .ThenBy(g => divisions.GetValueOrDefault(g.Key.divId, ""))
            .ThenBy(g => subjects.GetValueOrDefault(g.Key.SubjectId, ""))
            .Select(g =>
            {
                var className = standards.GetValueOrDefault(g.Key.StandardId, "—");
                var divName = divisions.GetValueOrDefault(g.Key.divId, "—");
                var subjectName = subjects.GetValueOrDefault(g.Key.SubjectId, "—");
                var hwIds = g.Select(x => x.hw.Id).Distinct().ToHashSet();
                var hwCount = hwIds.Count;
                var avgPerWeek = Math.Round(hwCount / spanWeeks, 2);

                // Avg completion rate per homework
                var rates = hwIds.Select(id =>
                {
                    var subs = submissionsByHw.GetValueOrDefault(id, new());
                    var divSubs = subs.Where(s => s.DivisionId == g.Key.divId).ToList();
                    var submitted = divSubs.Count(s => s.Status is SubmissionStatus.Submitted
                        or SubmissionStatus.Late or SubmissionStatus.Reviewed
                        or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);
                    return divSubs.Count > 0 ? (double)submitted / divSubs.Count * 100 : 0;
                }).ToList();
                var avgCompletion = rates.Any() ? Math.Round(rates.Average(), 2) : 0;

                return new Dictionary<string, string?>
                {
                    { "Class", className },
                    { "Division", divName },
                    { "Subject", subjectName },
                    { "HomeworkCount", hwCount.ToString() },
                    { "TotalQuestionsTasks", "—" },    // not in data model
                    { "AvgHomeworkPerWeek", avgPerWeek.ToString("F2") },
                    { "AvgCompletionRate", $"{avgCompletion}%" },
                    { "LoadStatus", ComputeLoadStatus(avgPerWeek, 3, 7) }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildAssignmentLoadAnalysisReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "AssignmentCount", Label = "Assignment Count" },
            new() { Id = "TotalMarks", Label = "Total Marks" },
            new() { Id = "AvgAssignmentsPerMonth", Label = "Average Assignments Per Month" },
            new() { Id = "SubmissionRate", Label = "Submission Rate" },
            new() { Id = "LoadStatus", Label = "Load Status" }
        };

        var (assignments, subjects, standards, divisions, _, submissions) =
            await LoadAssignmentContextAsync(request.Filters);

        if (!assignments.Any()) { payload.TotalCount = 0; return payload; }

        double spanMonths;
        if (request.Filters.FromDate.HasValue && request.Filters.ToDate.HasValue)
        {
            spanMonths = Math.Max(1, (request.Filters.ToDate.Value - request.Filters.FromDate.Value).TotalDays / 30.44);
        }
        else
        {
            var earliest = assignments.Min(a => a.CreationTime);
            var latest = assignments.Max(a => a.CreationTime);
            spanMonths = Math.Max(1, (latest - earliest).TotalDays / 30.44);
        }

        var submissionsByAssignment = submissions
            .GroupBy(s => s.AssignmentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var expanded = assignments.SelectMany(a =>
            GetAssignmentSchedules(a).Select(s => (a, divId: s.DivisionId))).ToList();

        var rows = expanded
            .GroupBy(x => (x.a.StandardId, x.divId, x.a.SubjectId))
            .OrderBy(g => standards.GetValueOrDefault(g.Key.StandardId, ""))
            .ThenBy(g => divisions.GetValueOrDefault(g.Key.divId, ""))
            .ThenBy(g => subjects.GetValueOrDefault(g.Key.SubjectId, ""))
            .Select(g =>
            {
                var className = standards.GetValueOrDefault(g.Key.StandardId, "—");
                var divName = divisions.GetValueOrDefault(g.Key.divId, "—");
                var subjectName = subjects.GetValueOrDefault(g.Key.SubjectId, "—");
                var aList = g.Select(x => x.a).Distinct().ToList();
                var aIds = aList.Select(a => a.Id).ToHashSet();

                var totalMarks = aList.Sum(a => (double)a.TotalMarks);
                var avgPerMonth = Math.Round(aList.Count / spanMonths, 2);

                var allSubs = aList.SelectMany(a =>
                    submissionsByAssignment.GetValueOrDefault(a.Id, new())
                    .Where(s => s.DivisionId == g.Key.divId)).ToList();
                var submitted = allSubs.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.Late or SubmissionStatus.Reviewed
                    or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);
                var submissionRate = allSubs.Count > 0
                    ? Math.Round((double)submitted / allSubs.Count * 100, 2) : 0;

                return new Dictionary<string, string?>
                {
                    { "Class", className },
                    { "Division", divName },
                    { "Subject", subjectName },
                    { "AssignmentCount", aList.Count.ToString() },
                    { "TotalMarks", totalMarks.ToString("F0") },
                    { "AvgAssignmentsPerMonth", avgPerMonth.ToString("F2") },
                    { "SubmissionRate", $"{submissionRate}%" },
                    { "LoadStatus", ComputeLoadStatus(avgPerMonth, 2, 4) }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildTeacherPerformanceInHomeworkEvaluationReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Teacher", Label = "Teacher" },
            new() { Id = "HomeworkAssigned", Label = "Homework Assigned" },
            new() { Id = "HomeworkEvaluated", Label = "Homework Evaluated" },
            new() { Id = "PendingEvaluation", Label = "Pending Evaluation" },
            new() { Id = "AvgEvaluationTime", Label = "Average Evaluation Time" },
            new() { Id = "EvaluationCompletionPercent", Label = "Evaluation Completion %" }
        };

        var (homeworks, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadHomeworkContextAsync(request.Filters);

        if (!homeworks.Any()) { payload.TotalCount = 0; return payload; }

        // Group homeworks by CreatorId (teacher)
        var hwByCreator = homeworks
            .Where(h => h.CreatorId.HasValue)
            .GroupBy(h => h.CreatorId!.Value)
            .ToList();

        var hwIds = homeworks.Select(h => h.Id).ToHashSet();
        var submissionsByHw = submissions
            .Where(s => s.HomeworkAssignmentId.HasValue && hwIds.Contains(s.HomeworkAssignmentId.Value))
            .GroupBy(s => s.HomeworkAssignmentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var rows = hwByCreator
            .OrderBy(g => teacherByUserId.GetValueOrDefault(g.Key, ""))
            .Select(g =>
            {
                var teacherName = teacherByUserId.GetValueOrDefault(g.Key, "—");
                var hwAssigned = g.Count();
                var allSubs = g.SelectMany(hw =>
                    submissionsByHw.GetValueOrDefault(hw.Id, new())).ToList();

                var evaluated = allSubs.Where(s => s.Status == SubmissionStatus.Reviewed
                    && s.ReviewedBy.HasValue).ToList();
                var pending = allSubs.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.NeedsReview or SubmissionStatus.Late);

                // Avg evaluation time = avg (ReviewedAt - SubmissionDate)
                var evalTimes = evaluated
                    .Where(s => s.ReviewedAt.HasValue && s.SubmissionDate.HasValue)
                    .Select(s => (s.ReviewedAt!.Value - s.SubmissionDate!.Value).TotalHours)
                    .ToList();
                var avgEvalHours = evalTimes.Any() ? Math.Round(evalTimes.Average(), 1) : 0;
                var avgEvalTimeStr = avgEvalHours < 24
                    ? $"{avgEvalHours} hrs"
                    : $"{Math.Round(avgEvalHours / 24, 1)} days";

                var total = evaluated.Count + pending;
                var completionPct = total > 0
                    ? Math.Round((double)evaluated.Count / total * 100, 2) : 0;

                return new Dictionary<string, string?>
                {
                    { "Teacher", teacherName },
                    { "HomeworkAssigned", hwAssigned.ToString() },
                    { "HomeworkEvaluated", evaluated.Count.ToString() },
                    { "PendingEvaluation", pending.ToString() },
                    { "AvgEvaluationTime", evalTimes.Any() ? avgEvalTimeStr : "—" },
                    { "EvaluationCompletionPercent", $"{completionPct}%" }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildStudentPerformanceTrendReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Student", Label = "Student" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "HomeworkAverage", Label = "Homework Average" },
            new() { Id = "AssignmentAverage", Label = "Assignment Average" },
            new() { Id = "PreviousPeriodScore", Label = "Previous Period Score" },
            new() { Id = "CurrentPeriodScore", Label = "Current Period Score" },
            new() { Id = "GrowthPercent", Label = "Growth %" }
        };

        if (request.Filters.StudentIds?.Any() != true) { payload.TotalCount = 0; return payload; }

        // Load both homework and assignment data
        var (homeworks, hwSubjects, hwStandards, hwDivisions, _, hwSubmissions) =
            await LoadHomeworkContextAsync(request.Filters);
        var (assignments, aSubjects, _, _, _, aSubmissions) =
            await LoadAssignmentContextAsync(request.Filters);

        var subjects = hwSubjects.Keys.Union(aSubjects.Keys)
            .ToDictionary(id => id, id => hwSubjects.ContainsKey(id) ? hwSubjects[id] : aSubjects[id]);

        var studentIds = request.Filters.StudentIds!;
        var studentQ = await studentRepository.GetQueryableAsync();
        var studentList = await asyncExecuter.ToListAsync(studentQ.Where(s => studentIds.Contains(s.Id)));
        var studentMap = studentList.ToDictionary(s => s.Id);

        // Split period in half if dates provided
        DateTime? midPoint = null;
        if (request.Filters.FromDate.HasValue && request.Filters.ToDate.HasValue)
            midPoint = request.Filters.FromDate.Value + (request.Filters.ToDate.Value - request.Filters.FromDate.Value) / 2;

        var hwSubjectMap = homeworks.ToDictionary(h => h.Id, h => h.SubjectId);
        var aSubjectMap = assignments.ToDictionary(a => a.Id, a => a.SubjectId);

        // Combine all subjectIds from both sources
        var allSubjectIds = hwSubmissions.Where(s => s.HomeworkAssignmentId.HasValue && hwSubjectMap.ContainsKey(s.HomeworkAssignmentId.Value))
            .Select(s => hwSubjectMap[s.HomeworkAssignmentId!.Value])
            .Union(aSubmissions.Where(s => s.AssignmentId.HasValue && aSubjectMap.ContainsKey(s.AssignmentId.Value))
            .Select(s => aSubjectMap[s.AssignmentId!.Value]))
            .Distinct().ToList();

        var rows = new List<Dictionary<string, string?>>();
        foreach (var studentId in studentIds)
        {
            if (!studentMap.TryGetValue(studentId, out var student)) continue;
            var studentName = BuildStudentName(student);

            foreach (var subjectId in allSubjectIds)
            {
                var subjectName = subjects.GetValueOrDefault(subjectId, "—");

                // Homework average (completion %) for this student+subject
                var hwSubs = hwSubmissions.Where(s => s.StudentId == studentId
                    && s.HomeworkAssignmentId.HasValue
                    && hwSubjectMap.GetValueOrDefault(s.HomeworkAssignmentId.Value) == subjectId).ToList();
                var hwSubmitted = hwSubs.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.Late or SubmissionStatus.Reviewed
                    or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);
                var hwAvg = hwSubs.Count > 0 ? Math.Round((double)hwSubmitted / hwSubs.Count * 100, 2) : 0;

                // Assignment average (marks %) for this student+subject
                var aSubs = aSubmissions.Where(s => s.StudentId == studentId
                    && s.AssignmentId.HasValue
                    && aSubjectMap.GetValueOrDefault(s.AssignmentId.Value) == subjectId
                    && s.Marks.HasValue).ToList();
                var aScores = aSubs.Select(s =>
                {
                    var aEntity = assignments.FirstOrDefault(a => a.Id == s.AssignmentId);
                    var total = (double)(s.TotalMarks ?? aEntity?.TotalMarks ?? 0);
                    return total > 0 ? (double)s.Marks!.Value / total * 100 : 0;
                }).ToList();
                var aAvg = aScores.Any() ? Math.Round(aScores.Average(), 2) : 0;

                if (hwSubs.Count == 0 && aSubs.Count == 0) continue;

                // Period split scores (using assignment marks as score proxy)
                string prevScore = "—", currScore = "—", growth = "—";
                if (midPoint.HasValue && aSubs.Any())
                {
                    var prevSubs = aSubs.Where(s => s.SubmissionDate.HasValue
                        && s.SubmissionDate.Value.UtcDateTime < midPoint.Value).ToList();
                    var currSubs = aSubs.Where(s => s.SubmissionDate.HasValue
                        && s.SubmissionDate.Value.UtcDateTime >= midPoint.Value).ToList();

                    double CalcAvgScore(List<StudentSubmissionEntity> list)
                    {
                        var scores = list.Select(s =>
                        {
                            var aEntity = assignments.FirstOrDefault(a => a.Id == s.AssignmentId);
                            var total = (double)(s.TotalMarks ?? aEntity?.TotalMarks ?? 0);
                            return total > 0 ? (double)s.Marks!.Value / total * 100 : 0;
                        }).ToList();
                        return scores.Any() ? Math.Round(scores.Average(), 2) : 0;
                    }

                    var prev = CalcAvgScore(prevSubs);
                    var curr = CalcAvgScore(currSubs);
                    prevScore = prevSubs.Any() ? $"{prev}%" : "—";
                    currScore = currSubs.Any() ? $"{curr}%" : "—";
                    if (prevSubs.Any() && currSubs.Any() && prev > 0)
                        growth = $"{Math.Round((curr - prev) / prev * 100, 2)}%";
                }

                rows.Add(new Dictionary<string, string?>
                {
                    { "Student", studentName },
                    { "Subject", subjectName },
                    { "HomeworkAverage", hwSubs.Count > 0 ? $"{hwAvg}%" : "—" },
                    { "AssignmentAverage", aScores.Any() ? $"{aAvg}%" : "—" },
                    { "PreviousPeriodScore", prevScore },
                    { "CurrentPeriodScore", currScore },
                    { "GrowthPercent", growth }
                });
            }
        }

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildClasswiseOverallHomeworkAssignmentReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "TotalHomework", Label = "Total Homework" },
            new() { Id = "TotalAssignments", Label = "Total Assignments" },
            new() { Id = "HomeworkCompletionPercent", Label = "Homework Completion %" },
            new() { Id = "AssignmentSubmissionPercent", Label = "Assignment Submission %" },
            new() { Id = "AverageMarks", Label = "Average Marks" },
            new() { Id = "OverallAcademicScore", Label = "Overall Academic Score" }
        };

        var (homeworks, hwSubjects, standards, divisions, _, hwSubmissions) =
            await LoadHomeworkContextAsync(request.Filters);
        var (assignments, _, _, _, _, aSubmissions) =
            await LoadAssignmentContextAsync(request.Filters);

        if (!homeworks.Any() && !assignments.Any()) { payload.TotalCount = 0; return payload; }

        var hwSubmissionsByHw = hwSubmissions
            .GroupBy(s => s.HomeworkAssignmentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());
        var aSubmissionsByA = aSubmissions
            .GroupBy(s => s.AssignmentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Collect all (standardId, divisionId) combinations
        var hwPairs = homeworks.SelectMany(h => GetHomeworkSchedules(h).Select(s => (h.StandardId, divId: s.DivisionId, hwId: h.Id)));
        var aPairs = assignments.SelectMany(a => GetAssignmentSchedules(a).Select(s => (a.StandardId, divId: s.DivisionId, aId: a.Id)));

        var allPairs = hwPairs.Select(x => (x.StandardId, x.divId))
            .Union(aPairs.Select(x => (x.StandardId, x.divId)))
            .Distinct().ToList();

        var rows = allPairs
            .OrderBy(p => standards.GetValueOrDefault(p.StandardId, ""))
            .ThenBy(p => divisions.GetValueOrDefault(p.divId, ""))
            .Select(p =>
            {
                var className = standards.GetValueOrDefault(p.StandardId, "—");
                var divName = divisions.GetValueOrDefault(p.divId, "—");

                var divHwIds = homeworks
                    .Where(h => h.StandardId == p.StandardId
                        && GetHomeworkSchedules(h).Any(s => s.DivisionId == p.divId))
                    .Select(h => h.Id).ToHashSet();
                var divAIds = assignments
                    .Where(a => a.StandardId == p.StandardId
                        && GetAssignmentSchedules(a).Any(s => s.DivisionId == p.divId))
                    .Select(a => a.Id).ToHashSet();

                // Homework completion
                var hwSubs = divHwIds.SelectMany(id => hwSubmissionsByHw.GetValueOrDefault(id, new())
                    .Where(s => s.DivisionId == p.divId)).ToList();
                var hwSubmitted = hwSubs.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.Late or SubmissionStatus.Reviewed
                    or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);
                var hwCompletion = hwSubs.Count > 0
                    ? Math.Round((double)hwSubmitted / hwSubs.Count * 100, 2) : 0;

                // Assignment submission
                var aSubs = divAIds.SelectMany(id => aSubmissionsByA.GetValueOrDefault(id, new())
                    .Where(s => s.DivisionId == p.divId)).ToList();
                var aSubmitted = aSubs.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.Late or SubmissionStatus.Reviewed
                    or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);
                var aSubmission = aSubs.Count > 0
                    ? Math.Round((double)aSubmitted / aSubs.Count * 100, 2) : 0;

                // Average marks (assignment marks %)
                var markedSubs = aSubs.Where(s => s.Marks.HasValue).ToList();
                var avgMarks = markedSubs.Any()
                    ? Math.Round(markedSubs.Select(s =>
                    {
                        var a = assignments.FirstOrDefault(a => a.Id == s.AssignmentId);
                        var total = (double)(s.TotalMarks ?? a?.TotalMarks ?? 0);
                        return total > 0 ? (double)s.Marks!.Value / total * 100 : 0;
                    }).Average(), 2)
                    : 0;

                var overallScore = Math.Round((hwCompletion + aSubmission + avgMarks) / 3, 2);

                return new Dictionary<string, string?>
                {
                    { "Class", className },
                    { "Division", divName },
                    { "TotalHomework", divHwIds.Count.ToString() },
                    { "TotalAssignments", divAIds.Count.ToString() },
                    { "HomeworkCompletionPercent", $"{hwCompletion}%" },
                    { "AssignmentSubmissionPercent", $"{aSubmission}%" },
                    { "AverageMarks", markedSubs.Any() ? $"{avgMarks}%" : "—" },
                    { "OverallAcademicScore", $"{overallScore}%" }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }
}
