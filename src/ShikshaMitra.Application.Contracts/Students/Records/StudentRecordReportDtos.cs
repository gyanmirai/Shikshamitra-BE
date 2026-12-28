using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.Records;

public class StudentRecordReportInput : PagedResultRequestDto
{
	public string ReportType { get; set; } = "Directory";
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Format { get; set; }
	public Guid? AcademicYearId { get; set; }
	public Guid? StudentId { get; set; }
	public Guid? BoardId { get; set; }
	public Guid? MediumId { get; set; }
	public Guid? StandardId { get; set; }
	public Guid? DivisionId { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public StudentListReportFilters? ListFilters { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DateOnly? AgeAsOf { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DateOnly? ExitFrom { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DateOnly? ExitTo { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DateOnly? BirthdayFrom { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DateOnly? BirthdayTo { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DateOnly? AdmissionFrom { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DateOnly? AdmissionTo { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? AdmissionTrack { get; set; }
	public string? Status { get; set; }
	[StringLength(80)] public string ClientKey { get; set; } = string.Empty;
}
public class StudentListReportFilters
{
	public bool Enhanced { get; set; } = true;
	public Guid[]? BoardIds { get; set; }
	public Guid[]? MediumIds { get; set; }
	public Guid[]? StandardIds { get; set; }
	public Guid[]? DivisionIds { get; set; }
	public string[]? Genders { get; set; }
	public string[]? RollNumberAvailability { get; set; }
	public string[]? GrNumberAvailability { get; set; }
	public string[]? ContactAvailability { get; set; }
	public string[]? AddressAvailability { get; set; }
	public string[]? Statuses { get; set; }
	public string[]? Sections { get; set; }
	public string[]? AdmissionTypes { get; set; }
	public string[]? ExitTypes { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? CapacityStatuses { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? IncludeEmptyDivisions { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? BirthDateAvailability { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MinimumAge { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MaximumAge { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? VerificationIssues { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? DemographicValues { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? ShowClassDivisionBreakdown { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? AadhaarStatuses { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? ApaarStatuses { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? ApaarConsentStatuses { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? UdiseStatuses { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? PenAvailability { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? UdiseCodeAvailability { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? ComplianceMissingFields { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? IdentityIssueTypes { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? RteStatuses { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? ScholarshipStatuses { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? CasteCertificateStatuses { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateOnly? LastUdiseExportFrom { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateOnly? LastUdiseExportTo { get; set; }
}
public class StudentRecordReportPreviewDto
{
	public List<string> Columns { get; set; } = [];
	public List<Dictionary<string, string?>> Rows { get; set; } = [];
	public long TotalCount { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public long? GrandTotal { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public long? SkippedCount { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public Dictionary<string, int>? Summary { get; set; }
	public DateTimeOffset AsOf { get; set; }
	[JsonIgnore]
	public List<StudentRecordReportSubject>? ExportSubjects { get; set; }
}
public sealed record StudentRecordReportSubject(Guid StudentId, Guid SourceId, Guid? ProfileYearId,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? OccurrenceDate = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? StandardId = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DivisionId = null)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public Guid? AdmissionSourceId { get; init; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? AdmissionEvidence { get; init; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? AgeVisible { get; init; }
}
public class StudentRecordReportHistoryInput : PagedResultRequestDto
{
	[MaxLength(40)] public string? ReportType { get; set; }
	[MaxLength(128)] public string? Search { get; set; }
	[MaxLength(64)] public string? Sorting { get; set; }
}
public class StudentRecordReportJobDto
{
	public Guid Id { get; set; }
	public string ReportType { get; set; } = string.Empty;
	public string Status { get; set; } = string.Empty;
	public string? ErrorCode { get; set; }
	public int? RowCount { get; set; }
	public DateTime CreationTime { get; set; }
	public DateTime? CompletedAt { get; set; }
	public DateTimeOffset ExpiresAt { get; set; }
	public bool CanDownload { get; set; }
	public string Format { get; set; } = "excel";
	public string FileName { get; set; } = string.Empty;
	public StudentRecordReportInput Request { get; set; } = new();
}
public interface IStudentRecordReportAppService : IApplicationService
{
	Task<StudentRecordReportPreviewDto> PreviewAsync(StudentRecordReportInput input);
	Task<StudentRecordReportJobDto> CreateAsync(StudentRecordReportInput input);
	Task<PagedResultDto<StudentRecordReportJobDto>> GetListAsync(PagedResultRequestDto input);
	Task<StudentRecordReportJobDto> CancelAsync(Guid id);
	Task<StudentPhotoDownloadDto> DownloadAsync(Guid id);
}
