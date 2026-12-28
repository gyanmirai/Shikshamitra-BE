using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionReportInput : PagedAndSortedResultRequestDto
{
	[Required, MaxLength(24)] public string ReportType { get; set; } = string.Empty;
	public Guid AcademicYearId { get; set; }
	public Guid? CycleId { get; set; }
	public Guid? OfferingId { get; set; }
	public Guid? BoardId { get; set; }
	public Guid? MediumId { get; set; }
	public Guid? StandardId { get; set; }
	public int? Track { get; set; }
	public DateOnly? From { get; set; }
	public DateOnly? To { get; set; }
	[MaxLength(16)] public string? DateBy { get; set; }
	[MaxLength(128)] public string? Search { get; set; }
	public int? Source { get; set; }
	public int? InquiryStatus { get; set; }
	public Guid? CounsellorId { get; set; }
	[MaxLength(16)] public string? FollowUp { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public AdmissionInquiryReportFilters? InquiryFilters { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public AdmissionApplicationReportFilters? ApplicationFilters { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public AdmissionDecisionReportFilters? DecisionFilters { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public AdmissionDocumentReportFilters? DocumentFilters { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public AdmissionReportScopeFilters? OverviewFilters { get; set; }
	public bool? IsTransferred { get; set; }
	[MaxLength(128)] public string? Stage { get; set; }
	public int? ApplicationStatus { get; set; }
	[MaxLength(16)] public string? PendingWith { get; set; }
	[MaxLength(16)] public string? DecisionStatus { get; set; }
	[MaxLength(16)] public string? FinalizationStatus { get; set; }
	[MaxLength(16)] public string? ActivationStatus { get; set; }
	[MaxLength(16)] public string? DocumentSection { get; set; }
	[MaxLength(128)] public string? DocumentType { get; set; }
	[MaxLength(24)] public string? DocumentStatus { get; set; }
	public bool? Required { get; set; }
	[MaxLength(8)] public string? GroupBy { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), MaxLength(8)] public string? Format { get; set; }
	[MaxLength(36)] public string? ClientKey { get; set; }
}

public class AdmissionReportScopeFilters
{
	public Guid[]? CycleIds { get; set; }
	public Guid[]? BoardIds { get; set; }
	public Guid[]? MediumIds { get; set; }
	public Guid[]? StandardIds { get; set; }
	public int[]? Tracks { get; set; }
	public Guid[]? OfferingIds { get; set; }
}

public class AdmissionInquiryReportFilters : AdmissionReportScopeFilters
{
	public int[]? Sources { get; set; }
	public int[]? InquiryStatuses { get; set; }
	public string[]? FollowUps { get; set; }
	public Guid[]? HandlerIds { get; set; }
	public Guid[]? FollowUpActorIds { get; set; }
}

public class AdmissionApplicationReportFilters : AdmissionReportScopeFilters
{
	public string[]? StageNames { get; set; }
	public int[]? Statuses { get; set; }
	public string[]? PendingWith { get; set; }
	public string[]? DateFields { get; set; }
}

public class AdmissionDecisionReportFilters : AdmissionReportScopeFilters
{
	public string[]? Outcomes { get; set; }
	public string[]? FinalizationStatuses { get; set; }
	public string[]? ActivationStatuses { get; set; }
	public string[]? DateFields { get; set; }
	public string? Queue { get; set; }
}

public class AdmissionDocumentReportFilters : AdmissionReportScopeFilters
{
	public string[]? DocumentTypes { get; set; }
	public string[]? Statuses { get; set; }
	public string[]? Requirements { get; set; }
}

public class AdmissionReportHistoryInput : PagedAndSortedResultRequestDto
{
	[MaxLength(24)] public string? ReportType { get; set; }
	[MaxLength(128)] public string? Search { get; set; }
}

public class AdmissionReportPreviewDto
{
	public List<string> Columns { get; set; } = [];
	public List<Dictionary<string, string?>> Rows { get; set; } = [];
	public int TotalCount { get; set; }
	public Dictionary<string, int>? Summary { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public AdmissionDecisionReportQueueCounts? DecisionQueues { get; set; }
	[JsonIgnore] public List<Guid>? SubjectIds { get; set; }
	[JsonIgnore] public List<Guid>? RelatedSetupCaseIds { get; set; }
}

public record AdmissionDecisionReportQueueCounts(int Decision, int Finalization, int Activation);

public record AdmissionReportOptionDto(Guid Id, string Name);

public record AdmissionReportOfferingOptionDto(Guid Id, string Name, Guid CycleId, Guid BoardId, Guid MediumId, Guid StandardId, int Track, string? BoardName, string? MediumName, string? StandardName);
public record AdmissionReportStageOptionDto(Guid OfferingId, string Name);

public class AdmissionReportOptionsDto
{
	public List<string> ReportTypes { get; set; } = [];
	public bool CanGenerate { get; set; }
	public string? AcademicYearName { get; set; }
	public List<string> DocumentSections { get; set; } = [];
	public List<AdmissionReportOptionDto> Cycles { get; set; } = [];
	public List<AdmissionReportOfferingOptionDto> Offerings { get; set; } = [];
	public List<AdmissionReportOptionDto> Counsellors { get; set; } = [];
	public List<AdmissionReportOptionDto> InquiryHandlers { get; set; } = [];
	public List<AdmissionReportOptionDto> FollowUpActors { get; set; } = [];
	public List<AdmissionReportStageOptionDto> ApplicationStages { get; set; } = [];
}

public class AdmissionReportJobDto
{
	public Guid Id { get; set; }
	public string ReportType { get; set; } = string.Empty;
	public string Status { get; set; } = string.Empty;
	public string Format { get; set; } = "excel";
	public DateTime CreationTime { get; set; }
	public DateTime? CompletedAt { get; set; }
	public DateTimeOffset ExpiresAt { get; set; }
	public int? RowCount { get; set; }
	public bool CanDownload { get; set; }
	public string? FileName { get; set; }
	public string? ErrorCode { get; set; }
	public AdmissionReportInput Request { get; set; } = new();
}
