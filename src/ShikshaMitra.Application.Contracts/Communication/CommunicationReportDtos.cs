using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ShikshaMitra.Communication;

public sealed record CommunicationReportOption(string Id, string Label, string Category, string Description);

public sealed record CommunicationReportOptions(
	Guid AcademicYearId, string AcademicYear, DateOnly StartDate, DateOnly EndDate,
	IReadOnlyList<CommunicationReportOption> Reports);

public sealed record CommunicationReportFilters
{
	[Required]
	public Guid AcademicYearId { get; init; }
	public DateOnly? FromDate { get; init; }
	public DateOnly? ToDate { get; init; }
	[StringLength(16)]
	public string? DateBasis { get; init; }
	[StringLength(24)]
	public string? Status { get; init; }
	[StringLength(120)]
	public string? Search { get; init; }
}

public sealed record CommunicationReportRequest
{
	[Required, StringLength(48)]
	public string ReportType { get; init; } = string.Empty;
	[Required, StringLength(8)]
	public string Format { get; init; } = "excel";
	public int Page { get; init; } = 1;
	public int PageSize { get; init; } = 25;
	[Required]
	public CommunicationReportFilters Filters { get; init; } = new();
}

public sealed record CommunicationReportColumn(string Id, string Label, string? Kind);

public sealed record CommunicationReportPreview(
	string ReportType, string AcademicYear, int TotalCount, int Page, int PageSize,
	IReadOnlyList<CommunicationReportColumn> Columns, IReadOnlyList<Dictionary<string, string?>> Rows,
	CommunicationReportFilters NormalizedFilters, IReadOnlyList<string> AppliedFilters);

public sealed record CommunicationReportExport(
	Guid JobId, string ReportType, string Format, string Status, DateTime CreatedAt,
	DateTime? CompletedAt, DateTime ExpiresAt, string FileName);

public sealed record CommunicationReportQueued(Guid JobId, string Status);

public sealed record CommunicationReportFile(byte[] Bytes, string FileName, string ContentType);
