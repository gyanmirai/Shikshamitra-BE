using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Registration;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Entities;
using StandardEntity = ShikshaMitra.TenantSettings.Standards.Standard;
using DivisionEntity = ShikshaMitra.TenantSettings.Divisions.Division;
using AcademicYearEntity = ShikshaMitra.TenantSettings.AcademicYears.AcademicYear;
using EducationMediumEntity = ShikshaMitra.TenantSettings.EducationMediums.EducationMedium;

namespace ShikshaMitra.Academic.StudentAcademic360;

public partial class StudentAcademic360AppService
{
    private static List<StudentAcademic360AlertDto> BuildAlerts(
        StudentAcademic360AttendanceDto attendance,
        StudentAcademic360LearningTaskSummaryDto tasks,
        IReadOnlyCollection<StudentAcademic360ExamResultDto> exams,
        TimetableResponseDto timetable)
    {
        var alerts = new List<StudentAcademic360AlertDto>();
        if (attendance.TotalDays > 0 && attendance.Percentage < 75)
        {
            alerts.Add(new StudentAcademic360AlertDto
            {
                Severity = "Attention",
                Title = "Low attendance",
                Message = $"Attendance is {attendance.Percentage}%.",
                Source = "Attendance",
                Evidence = $"{attendance.PresentDays}/{attendance.TotalDays} attendance days present.",
                SuggestedAction = "Review recent absences and plan a follow-up with the class teacher."
            });
        }

        if (tasks.Pending > 0 || tasks.Late > 0)
        {
            alerts.Add(new StudentAcademic360AlertDto
            {
                Severity = tasks.Late > 0 ? "Important" : "Attention",
                Title = "Learning tasks pending",
                Message = $"{tasks.Pending} pending and {tasks.Late} late tasks found.",
                Source = "HomeworkAssignment",
                Evidence = $"{tasks.TotalAssigned} total homework/assignment records.",
                SuggestedAction = tasks.Late > 0 ? "Send a reminder or create a short completion plan." : "Review pending tasks with the student."
            });
        }

        if (exams.Any(e => e.ResultStatus.Contains("Fail", StringComparison.OrdinalIgnoreCase)))
        {
            alerts.Add(new StudentAcademic360AlertDto
            {
                Severity = "Urgent",
                Title = "Exam result needs attention",
                Message = "One or more exam results are marked as failed.",
                Source = "Examination",
                Evidence = "At least one result status contains Fail.",
                SuggestedAction = "Review subject marks and create a remedial support plan."
            });
        }

        if (timetable == null || timetable.TotalSlots == 0)
        {
            alerts.Add(new StudentAcademic360AlertDto
            {
                Severity = "Information",
                Title = "Timetable not available",
                Message = "No timetable is configured for this student's class and division.",
                Source = "Timetable",
                Evidence = "No timetable slots were returned for the student's class/division.",
                SuggestedAction = "Publish the class timetable to show upcoming lectures."
            });
        }

        return alerts;
    }

    private static StudentAcademic360HealthDto? BuildAcademicHealth(
        StudentAcademic360AttendanceDto attendance,
        StudentAcademic360LearningTaskSummaryDto tasks,
        IReadOnlyCollection<StudentAcademic360ExamResultDto> exams)
    {
        var scores = RecordedExamScores(exams).ToList();
        return ScoreAcademicHealth(
            (attendance.Percentage, attendance.AbsentDays),
            (tasks.TotalAssigned, tasks.Submitted, tasks.Late),
            (scores.Count, scores.Count > 0 ? scores.Average() : 0, scores.Count >= 2 && scores[0] >= scores[^1]));
    }

    internal static StudentAcademic360HealthDto ScoreAcademicHealth(
        (double? Percentage, int Absences) attendance,
        (int Assigned, int Submitted, int Late) homework,
        (int Count, double Average, bool IsImproving) exams)
    {
        var factors = new List<StudentAcademic360HealthFactorDto>();
        if (attendance.Percentage is double percentage)
            factors.Add(new() { Label = "Attendance", Earned = (int)Math.Round(percentage / 4), Maximum = 25, Evidence = $"{percentage}% attendance" });
        if (homework.Assigned > 0)
            factors.Add(new() { Label = "Homework", Earned = (int)Math.Round(homework.Submitted * 25d / homework.Assigned), Maximum = 25, Evidence = $"{homework.Submitted}/{homework.Assigned} submitted" });
        if (exams.Count > 0)
            factors.Add(new() { Label = "Examinations", Earned = (int)Math.Round(exams.Average * 0.3), Maximum = 30, Evidence = $"{Math.Round(exams.Average, 2)}% average" });
        if (factors.Count == 0)
        {
            return new StudentAcademic360HealthDto
            {
                Score = null,
                Status = "Insufficient Data",
                Trend = "Not enough data",
                Explanation = "Attendance, learning task, or examination records are required before calculating a reliable academic health score."
            };
        }

        if (attendance.Percentage.HasValue || homework.Assigned > 0)
        {
            var evidence = new List<string>();
            if (homework.Assigned > 0) evidence.Add($"{homework.Late} late tasks");
            if (attendance.Percentage.HasValue) evidence.Add($"{attendance.Absences} absences");
            factors.Add(new()
            {
                Label = "Consistency", Maximum = 10,
                Earned = homework.Late == 0 && attendance.Absences <= 2 ? 10 : 5,
                Evidence = string.Join(", ", evidence)
            });
        }
        if (exams.Count >= 2)
            factors.Add(new() { Label = "Improvement", Earned = exams.IsImproving ? 10 : 6, Maximum = 10, Evidence = "Compared the latest and earliest scored exams" });

        var score = Math.Clamp((int)Math.Round(100d * factors.Sum(factor => factor.Earned) / factors.Sum(factor => factor.Maximum)), 0, 100);

        return new StudentAcademic360HealthDto
        {
            Score = score,
            Status = score >= 80 ? "On Track" : score >= 65 ? "Improving" : score >= 50 ? "Needs Attention" : "Support Recommended",
            Trend = exams.Count >= 2 && exams.IsImproving ? "Improving" : "Monitoring",
            Explanation = "The score is scaled to 100 using the factors with available records.",
            Factors = factors
        };
    }

    private static List<StudentAcademic360KpiDto> BuildKpis(
        StudentAcademic360AttendanceDto attendance,
        StudentAcademic360LearningTaskSummaryDto tasks,
        IReadOnlyCollection<StudentAcademic360ExamResultDto> exams,
        StudentAcademic360HealthDto? health)
    {
        var homeworkRate = tasks.TotalAssigned == 0 ? (double?)null : Math.Round(tasks.Submitted * 100d / tasks.TotalAssigned, 2);
        var scores = RecordedExamScores(exams).ToList();
        var examAverage = scores.Count == 0 ? (double?)null : Math.Round(scores.Average(), 2);

        return
        [
            new() { Key = "attendance", Label = "Attendance", DisplayValue = attendance.Percentage is null ? "No data" : $"{attendance.Percentage}%", Status = attendance.Percentage is null ? "no-data" : attendance.Percentage >= 75 ? "good" : "attention", Trend = "Last 30 days", DataSource = "Student attendance", Tooltip = "Submitted attendance credits divided by eligible day credits. Excluded leave is omitted." },
            new() { Key = "homework", Label = "Homework Completion", DisplayValue = homeworkRate.HasValue ? $"{homeworkRate}%" : "No data", Status = homeworkRate.HasValue ? homeworkRate >= 80 ? "good" : "attention" : "no-data", Trend = $"{tasks.Pending} pending", DataSource = "Homework and assignment submissions", Tooltip = "Submitted tasks divided by assigned tasks." },
            new() { Key = "examAverage", Label = "Exam Average", DisplayValue = examAverage.HasValue ? $"{examAverage}%" : "No data", Status = examAverage.HasValue ? examAverage >= 60 ? "good" : "attention" : "no-data", Trend = $"{scores.Count} exams", DataSource = "Exam marks and results", Tooltip = "Average percentage across recent exams." },
            new() { Key = "health", Label = "Academic Health", DisplayValue = health?.Score.HasValue == true ? $"{health.Score}/100" : "Insufficient data", Status = health?.Status ?? "no-data", Trend = health?.Trend ?? "Not enough data", DataSource = "Academic 360 summary", Tooltip = health?.Explanation ?? "Requires attendance, homework, or exam data." }
        ];
    }

    private static List<StudentAcademic360UpcomingItemDto> BuildUpcomingItems(
        TimetableResponseDto timetable,
        StudentAcademic360LearningTaskSummaryDto tasks,
        IReadOnlyCollection<StudentAcademic360ExamResultDto> exams)
    {
        var today = DateTime.UtcNow.Date;
        var items = tasks.RecentTasks
            .Where(t => t.DueDate.Date >= today.AddDays(-7))
            .Select(t => new StudentAcademic360UpcomingItemDto
            {
                Date = t.DueDate.Date,
                Title = $"{t.Type}: {t.Title}",
                Type = t.Type,
                Status = t.Status,
                IsOverdue = t.DueDate.Date < today && t.StatusCode is (int)SubmissionStatus.NotSubmitted or (int)SubmissionStatus.Late
            })
            .ToList();

        if (timetable is { TotalSlots: > 0 })
        {
            items.Add(new StudentAcademic360UpcomingItemDto
            {
                Date = today,
                Title = $"{timetable.OccupiedSlots}/{timetable.TotalSlots} timetable slots configured",
                Type = "Timetable",
                Status = "Available"
            });
        }

        items.AddRange(exams.Take(3).Select(e => new StudentAcademic360UpcomingItemDto
        {
            Date = today,
            Title = e.ExamName,
            Type = "Exam",
            Status = e.ResultStatus
        }));

        return items.OrderBy(i => i.Date).ThenBy(i => i.Time).Take(12).ToList();
    }

    private static string ResolveEvaluationStatus(SubmissionRead? submission)
    {
        if (submission == null || submission.Status is SubmissionStatus.NotSubmitted or SubmissionStatus.Draft)
        {
            return "Not Started";
        }

        return submission.Status == SubmissionStatus.Reviewed || submission.Marks.HasValue
            ? "Completed"
            : "In Progress";
    }

    private static List<StudentAcademic360TimelineEventDto> BuildTimeline(
        StudentAcademic360AttendanceDto attendance,
        StudentAcademic360LearningTaskSummaryDto tasks,
        IReadOnlyCollection<StudentAcademic360ExamResultDto> exams,
        IReadOnlyCollection<StudentAcademic360AlertDto> alerts)
    {
        var events = new List<StudentAcademic360TimelineEventDto>();
        events.AddRange(attendance.RecentHistory.Take(10).Select(a => new StudentAcademic360TimelineEventDto
        {
            Date = a.Date,
            Type = "Attendance",
            Title = $"Attendance marked {a.Status}",
            Description = a.Remarks ?? "Attendance record",
            Severity = a.Status == AttendanceStatus.Absent ? "Attention" : "Information",
            Source = "Attendance"
        }));
        events.AddRange(tasks.RecentTasks.Take(10).Select(t => new StudentAcademic360TimelineEventDto
        {
            Date = t.DueDate,
            Type = t.Type,
            Title = t.Title,
            Description = $"{t.SubjectName} | {t.Status}",
            Severity = t.StatusCode == (int)SubmissionStatus.Late ? "Important" : "Information",
            Source = "Learning"
        }));
        events.AddRange(exams.Take(10).Select(e => new StudentAcademic360TimelineEventDto
        {
            Date = DateTime.UtcNow.Date,
            Type = "Exam",
            Title = e.ExamName,
            Description = e.Percentage.HasValue && !e.ResultStatus.Equals("Absent", StringComparison.OrdinalIgnoreCase)
                ? $"{e.Percentage}% | {e.ResultStatus}" : e.ResultStatus,
            Severity = e.ResultStatus.Contains("Fail", StringComparison.OrdinalIgnoreCase) ? "Important" : "Information",
            Source = "Examination"
        }));
        events.AddRange(alerts.Select(a => new StudentAcademic360TimelineEventDto
        {
            Date = a.Date ?? DateTime.UtcNow.Date,
            Type = "Alert",
            Title = a.Title,
            Description = a.Message,
            Severity = a.Severity,
            Source = a.Source
        }));

        return events.OrderByDescending(e => e.Date).Take(30).ToList();
    }

    private static List<StudentAcademic360AchievementDto> BuildAchievements(
        StudentAcademic360AttendanceDto attendance,
        StudentAcademic360LearningTaskSummaryDto tasks,
        IReadOnlyCollection<StudentAcademic360ExamResultDto> exams,
        IReadOnlyCollection<StudentAcademic360SubjectPerformanceDto> subjects)
    {
        var achievements = new List<StudentAcademic360AchievementDto>();
        if (attendance.TotalDays > 0 && attendance.Percentage >= 90)
        {
            achievements.Add(new() { Title = "Strong attendance", Description = $"{attendance.Percentage}% attendance in the selected period.", Source = "Attendance" });
        }
        if (tasks.TotalAssigned > 0 && tasks.Late == 0)
        {
            achievements.Add(new() { Title = "On-time learning tasks", Description = "No late homework or assignments found.", Source = "Learning" });
        }
        var bestSubject = subjects.OrderByDescending(s => s.AveragePercentage).FirstOrDefault();
        if (bestSubject != null)
        {
            achievements.Add(new() { Title = $"Strong in {bestSubject.SubjectName}", Description = $"{bestSubject.AveragePercentage}% average across {bestSubject.ExamCount} assessments.", Source = "Examination" });
        }
        if (exams.Any(e => e.Percentage >= 85))
        {
            achievements.Add(new() { Title = "High exam performance", Description = "At least one recent exam score is 85% or above.", Source = "Examination" });
        }
        return achievements;
    }

    private static StudentAcademic360DataCompletenessDto BuildDataCompleteness(
        StudentAcademic360AttendanceDto attendance,
        StudentAcademic360LearningTaskSummaryDto tasks,
        IReadOnlyCollection<StudentAcademic360ExamResultDto> exams,
        TimetableResponseDto timetable,
        IReadOnlyCollection<StudentAcademic360SubjectPerformanceDto> subjects)
    {
        var available = new List<string>();
        var missing = new List<string>();
        AddCompleteness(attendance.TotalDays > 0, "Attendance history", available, missing);
        AddCompleteness(tasks.TotalAssigned > 0, "Homework and assignment data", available, missing);
        AddCompleteness(exams.Count > 0, "Exam result data", available, missing);
        AddCompleteness(timetable is { TotalSlots: > 0 }, "Published timetable", available, missing);
        AddCompleteness(subjects.Count > 0, "Subject performance", available, missing);
        var percentage = (int)Math.Round(available.Count * 100d / (available.Count + missing.Count));

        return new StudentAcademic360DataCompletenessDto
        {
            Percentage = percentage,
            Status = percentage == 100 ? "Complete" : percentage >= 60 ? "Partial data" : "Limited data",
            AvailableItems = available,
            MissingItems = missing
        };
    }

    private static List<StudentAcademic360SourceSnapshotDto> BuildSourceSnapshot(
        StudentAcademic360AttendanceDto attendance,
        StudentAcademic360LearningTaskSummaryDto tasks,
        IReadOnlyCollection<StudentAcademic360ExamResultDto> exams,
        TimetableResponseDto timetable,
        IReadOnlyCollection<StudentAcademic360SubjectPerformanceDto> subjects)
    {
        return
        [
            new()
            {
                Source = "Attendance",
                Count = attendance.TotalDays,
                Status = attendance.TotalDays > 0 ? "Available" : "No data",
                LastUpdatedAtUtc = attendance.RecentHistory.FirstOrDefault()?.Date
            },
            new()
            {
                Source = "HomeworkAssignment",
                Count = tasks.TotalAssigned,
                Status = tasks.TotalAssigned > 0 ? "Available" : "No data",
                LastUpdatedAtUtc = tasks.RecentTasks.OrderByDescending(x => x.DueDate).FirstOrDefault()?.DueDate
            },
            new()
            {
                Source = "Examination",
                Count = exams.Count,
                Status = exams.Count > 0 ? "Available" : "No data"
            },
            new()
            {
                Source = "Timetable",
                Count = timetable.TotalSlots,
                Status = timetable.TotalSlots > 0 ? "Available" : "No data"
            },
            new()
            {
                Source = "SubjectPerformance",
                Count = subjects.Count,
                Status = subjects.Count > 0 ? "Available" : "No data"
            }
        ];
    }

    private static void AddCompleteness(bool condition, string label, ICollection<string> available, ICollection<string> missing)
    {
        if (condition)
        {
            available.Add(label);
        }
        else
        {
            missing.Add(label);
        }
    }

    private async Task<Dictionary<Guid, string>> LoadSubjectNamesAsync(IEnumerable<Guid> subjectIds)
    {
        var ids = subjectIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var subjectQuery = await subjectRepository.GetQueryableAsync();
        var subjects = await AsyncExecuter.ToListAsync(subjectQuery.Where(subject => ids.Contains(subject.Id))
            .Select(subject => new { subject.Id, subject.Name, subject.DisplayName }));
        return subjects.ToDictionary(s => s.Id, s => string.IsNullOrWhiteSpace(s.DisplayName) ? s.Name : s.DisplayName!);
    }

    private (DateTime StartDate, DateTime EndDate) ResolveAttendanceDateRange(DateTime? startDate, DateTime? endDate)
    {
        var now = Clock.Now.Date;
        var defaultStart = now.AddDays(-30);
        var start = (startDate ?? defaultStart).Date;
        var end = (endDate ?? now).Date;
        return start <= end ? (start, end) : (end, start);
    }

    private static bool IsSubmitted(SubmissionStatus status) =>
        status is SubmissionStatus.Submitted or SubmissionStatus.Late or SubmissionStatus.Reviewed
            or SubmissionStatus.Excused or SubmissionStatus.NeedsReview;

    private static string BuildStudentName(string? firstName, string? middleName, string? lastName) =>
        string.Join(" ", new[] { firstName, middleName, lastName }.Where(x => !string.IsNullOrWhiteSpace(x))).Trim();

    private sealed class LearningTaskRead
    {
        public Guid Id { get; init; }
        public Guid SubjectId { get; init; }
        public string Title { get; init; } = string.Empty;
        public DateTime CreationTime { get; init; }
        public DateTime AssignedDate { get; init; }
        public DateTime? DueDate { get; init; }
        public decimal? TotalMarks { get; init; }
    }

    private sealed class SubmissionRead
    {
        public Guid Id { get; init; }
        public Guid? HomeworkAssignmentId { get; init; }
        public Guid? AssignmentId { get; init; }
        public SubmissionStatus Status { get; init; }
        public DateTimeOffset? SubmissionDate { get; init; }
        public DateTime CreationTime { get; init; }
        public DateTimeOffset? ReviewedAt { get; init; }
        public DateTimeOffset? GradedDate { get; init; }
        public decimal? Marks { get; init; }
        public decimal? TotalMarks { get; init; }
        public string? Feedback { get; init; }
    }
}
