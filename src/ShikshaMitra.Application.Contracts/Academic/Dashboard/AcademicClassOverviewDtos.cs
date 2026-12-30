using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ShikshaMitra.Academic.Dashboard;

public record AcademicClassOverviewDto(DateOnly AsOfDate, DateOnly WeekStart, DateOnly WeekEnd,
    IReadOnlyList<AcademicClassOverviewRowDto> Rows);

/// <summary>
/// A permitted division and its source-specific dashboard metrics.
/// Null means that the metric is unavailable, not applicable or not permitted.
/// </summary>
public class AcademicClassOverviewRowDto
{
    public Guid StandardId { get; set; }
    public string StandardName { get; set; } = "";
    public Guid DivisionId { get; set; }
    public string DivisionName { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool? TeacherMapped { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? EnrolledStudents { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? RecordedProgress { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? RecordedProgressRecordCount { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? SavedTimetables { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? WeeklyEntries { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? SavedLessonPlans { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? PublishedTaskSchedules { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? SubmissionsWithoutRecordedReview { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? UncoveredPeriods { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? MissingLessonLogs { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? OverdueLessonPlans { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? MarksAwaitingReview { get; set; }
}
