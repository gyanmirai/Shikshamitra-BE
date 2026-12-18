using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Transport;

public static class TransportReportWorkspaceConstants
{
	public const string JobPrefix = "Transport:";
}

public class TransportReportRequestDto
{
	[Required, StringLength(32)] public string ReportType { get; set; } = string.Empty;
	public Guid AcademicYearId { get; set; }
	public Guid AcademicMediumId { get; set; }
	[StringLength(8)] public string Format { get; set; } = "pdf";
	public Guid? RouteId { get; set; }
	public Guid? StopId { get; set; }
	public Guid? VehicleId { get; set; }
	public Guid? StaffId { get; set; }
	public Guid? StandardId { get; set; }
	public Guid? DivisionId { get; set; }
	[StringLength(128)] public string? ZoneId { get; set; }
	[StringLength(16)] public string? Direction { get; set; }
	[StringLength(80)] public string? Status { get; set; }
	[StringLength(128)] public string? DocumentType { get; set; }
	public DateOnly? From { get; set; }
	public DateOnly? To { get; set; }
	public DateOnly? AsOf { get; set; }
	public int? ExpiryDays { get; set; }
	[StringLength(128)] public string? Sorting { get; set; }
	[Range(0, int.MaxValue)] public int SkipCount { get; set; }
	[Range(1, 100)] public int MaxResultCount { get; set; } = 25;
	[StringLength(40)] public string? ClientKey { get; set; }
}

public class TransportReportPreviewDto
{
	public List<TransportReportColumnDto> Columns { get; set; } = [];
	public List<Dictionary<string, string?>> Rows { get; set; } = [];
	public int TotalCount { get; set; }
	public Dictionary<string, decimal> Summary { get; set; } = new();
	[JsonIgnore] public Guid[] StudentIds { get; set; } = [];
	[JsonIgnore] public Guid[] EmployeeIds { get; set; } = [];
	[JsonIgnore] public Guid[] FinanceAccountIds { get; set; } = [];
}

public record TransportReportOption(string Id, string Name, string? StandardId = null);

public record TransportReportDefinitionDto(string Id, string Name, string Description, string Category,
	string Icon, string[] Filters, string[] Statuses, TransportReportOption[]? DocumentTypes = null,
	string[]? Directions = null);

public class TransportReportOptionsDto
{
	public List<TransportReportDefinitionDto> ReportTypes { get; set; } = [];
	public bool CanGenerate { get; set; }
	public string? AcademicYearName { get; set; }
	public Dictionary<string, List<TransportReportOption>> Options { get; set; } = new();
}

public class TransportReportHistoryInput : PagedAndSortedResultRequestDto
{
	public Guid AcademicYearId { get; set; }
	public Guid AcademicMediumId { get; set; }
	[StringLength(32)] public string? ReportType { get; set; }
	[StringLength(128)] public string? Search { get; set; }
}

public class TransportReportJobDto
{
	public Guid Id { get; set; }
	public string ReportType { get; set; } = string.Empty;
	public string Status { get; set; } = string.Empty;
	public string Format { get; set; } = string.Empty;
	public DateTime CreationTime { get; set; }
	public DateTime? CompletedAt { get; set; }
	public DateTimeOffset ExpiresAt { get; set; }
	public int? RowCount { get; set; }
	public bool CanDownload { get; set; }
	public TransportReportRequestDto Request { get; set; } = new();
	public string? FileName { get; set; }
	public string? ErrorCode { get; set; }
}
