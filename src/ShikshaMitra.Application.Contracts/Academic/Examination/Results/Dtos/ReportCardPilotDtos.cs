using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace ShikshaMitra.Academic.Examination.Results.Dtos;

public class ReportCardPilotInput
{
    public Guid ExamId { get; set; }
    public Guid DivisionId { get; set; }
    public Guid StudentId { get; set; }

    [StringLength(500)]
    public string? Remarks { get; set; }
}

public class PublishReportCardPilotInput : ReportCardPilotInput
{
    [Required, StringLength(64, MinimumLength = 64)]
    public string PreviewToken { get; set; } = string.Empty;
}

public record ReportCardPilotDto(ReportCardPilotCardDto Card, DateTime? PublishedAt, string? PreviewToken,
    bool CanPublish, IReadOnlyList<string> Blockers);

public record ReportCardPilotCardDto(string TemplateVersion, string SchoolName, string StudentName, string ClassName,
    string DivisionName, string TermName, decimal TotalMarks, decimal ObtainedMarks, decimal Percentage,
    string Grade, string Result, IReadOnlyList<ReportCardPilotRowDto> Rows, string? Remarks,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? TemplateRevisionId = null);

public record ReportCardPilotRowDto(string Subject, decimal? Obtained, decimal Maximum, string? Grade, string Status,
    IReadOnlyList<string> Components, Guid? SubjectId = null, IReadOnlyList<ReportCardPilotRowDto>? ComponentRows = null);
