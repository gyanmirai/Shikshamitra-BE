using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ShikshaMitra.Academic.Examination.Results.Dtos;

// ─── Request DTOs ─────────────────────────────────────────────────────────────

public class GenerateResultRequestDto
{
    public Guid ExamId { get; set; }
    public Guid DivisionId { get; set; }

    /// <summary>
    /// When true, allows regeneration while the result is still in Generated draft status.
    /// Published and frozen results require a dedicated unlock or correction workflow.
    /// </summary>
    public bool ForceRegenerate { get; set; } = false;
}

public class PublishResultRequestDto
{
    public Guid ResultHeaderId { get; set; }
}

public class FreezeResultRequestDto
{
    public Guid ResultHeaderId { get; set; }
    public string? Remarks { get; set; }
}

// ─── Response DTOs ────────────────────────────────────────────────────────────

public class ResultHeaderDto
{
    public Guid Id { get; set; }
    public Guid ExamId { get; set; }
    public Guid DivisionId { get; set; }
    public string Status { get; set; } = string.Empty;   // "Generated" | "Published" | "Frozen"
    public int StatusCode { get; set; }

    public DateTime? GeneratedOn { get; set; }
    public string? GeneratedByName { get; set; }

    public DateTime? PublishedOn { get; set; }
    public DateTime? FrozenOn { get; set; }

    public string? Remarks { get; set; }

    // Summary counts (populated on generate/refresh)
    public int TotalStudents { get; set; }
    public int Appeared { get; set; }
    public int Passed { get; set; }
    public int Failed { get; set; }
    public int Compartment { get; set; }
    public int Absent { get; set; }
    public double PassPercentage { get; set; }
    public double HighestPercentage { get; set; }
    public double AveragePercentage { get; set; }
}

public class ResultAnalyticsDto
{
    public Guid ResultHeaderId { get; set; }
    public int TotalStudents { get; set; }
    public int Appeared { get; set; }
    public int Passed { get; set; }
    public int Failed { get; set; }
    public int Compartment { get; set; }
    public int Absent { get; set; }
    public double PassPercentage { get; set; }
    public double HighestPercentage { get; set; }
    public double LowestPercentage { get; set; }
    public double AveragePercentage { get; set; }
    public Dictionary<string, int> GradeDistribution { get; set; } = new();
}

// ─── Readiness Check DTOs ─────────────────────────────────────────────────────

public class ResultReadinessDto
{
    public Guid ExamId { get; set; }
    public Guid DivisionId { get; set; }
    public bool IsReady { get; set; }
    public int Percentage { get; set; }
    public int RequiredSubjects { get; set; }
    public int CompletedSubjects { get; set; }
    public int MissingMarks { get; set; }
    public int BlockerCount { get; set; }
    public int WarningCount { get; set; }
    public List<string> PendingSubjects { get; set; } = new();
    public List<ReadinessCheckDto> Checks { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ExamSubjectProgressDto>? SubjectProgress { get; set; }
}

public record ExamSubjectProgressDto(Guid SubjectId, string SubjectName, int RequiredEntries, int MarksEntered,
    int RecordedAbsences, int OtherAttendance, int MissingEntries, int AwaitingReview, int WorkflowStatus);

public class ReadinessCheckDto
{
    public string Label { get; set; } = string.Empty;
    public bool Passed { get; set; }
    public string? Hint { get; set; }
    public string Severity { get; set; } = "success";
    public string? FixTarget { get; set; }
}

public class StudentResultListItemDto
{
    public Guid StudentId { get; set; }
    public string StudentName { get; set; } = string.Empty;
    public int? RollNo { get; set; }
    public double ObtainedMarks { get; set; }
    public double TotalMarks { get; set; }
    public double Percentage { get; set; }
    public string Grade { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
}

public class StudentResultViewDto
{
    public Guid StudentId { get; set; }
    public string StudentName { get; set; } = string.Empty;
    public string GrNo { get; set; } = string.Empty;
    public string RollNo { get; set; } = string.Empty;
    public string DateOfBirth { get; set; } = string.Empty;
    public string ClassName { get; set; } = string.Empty;
    public string DivisionName { get; set; } = string.Empty;
    public string ExamName { get; set; } = string.Empty;

    public string Grade { get; set; } = string.Empty;
    public int? Rank { get; set; }
    public int TotalStudentsInClass { get; set; }
    public string TotalMarks { get; set; } = string.Empty;
    public string ObtainedMarks { get; set; } = string.Empty;
    public string Percentage { get; set; } = string.Empty;
    public string AttendancePercentage { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;

    public List<StudentSubjectMarkDto> Subjects { get; set; } = new();

    [JsonIgnore]
    public ExamStudentResultStatus? CurrentReportCardStatus { get; set; }

    [JsonIgnore]
    public string? CurrentReportCardGrade { get; set; }
}

public class StudentSubjectMarkDto
{
    public string SubjectName { get; set; } = string.Empty;
    public string MaxMarks { get; set; } = string.Empty;
    public string MarksObtained { get; set; } = string.Empty;
    public string Grade { get; set; } = string.Empty;
    public string Remarks { get; set; } = string.Empty;
    public bool? IsPassed { get; set; }

    [JsonIgnore]
    public ReportCardPilotRowDto? ReportCardPaper { get; set; }

    [JsonIgnore]
    public bool IsMarkReleased { get; set; }
}
