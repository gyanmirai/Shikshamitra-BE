using System;
using System.Linq;
using Volo.Abp;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public static class AdmissionReportCriteria
{
	internal const string JobPrefix = "Admissions:";
	internal const string ExcelFormat = "excel";
	internal const string PdfFormat = "pdf";
	internal const string InvalidCode = "Students:Admissions:InvalidReport";
	internal static readonly string[] Types = ["Overview", "Inquiry", "Applications", "Documents", "Decisions"];

	private static readonly TimeZoneInfo SchoolZone = AdmissionAssessmentSchedulingService.SchoolTimeZone();

	public static void Normalize(AdmissionReportInput input)
	{
		if (!Types.Contains(input.ReportType, StringComparer.Ordinal) || input.AcademicYearId == Guid.Empty ||
			input.From > input.To || input.From == DateOnly.MinValue || input.To == DateOnly.MinValue ||
			input.From == DateOnly.MaxValue || input.To == DateOnly.MaxValue ||
			input.Track is < 0 or > 3 || input.Source.HasValue && !Enum.IsDefined((AdmissionInquirySource)input.Source.Value) ||
			input.InquiryStatus.HasValue && !Enum.IsDefined((AdmissionInquiryStatus)input.InquiryStatus.Value) ||
			input.ApplicationStatus.HasValue && !Enum.IsDefined((AdmissionApplicationStatus)input.ApplicationStatus.Value))
			throw new BusinessException(InvalidCode);

		// Preserve the serialized request for Excel jobs created before formats were introduced.
		input.Format = Pick(input.Format, PdfFormat, ExcelFormat) == PdfFormat ? PdfFormat : null;
		input.Search = Clean(input.Search);
		input.Sorting = Clean(input.Sorting);
		input.Stage = Clean(input.Stage);
		input.DocumentType = Clean(input.DocumentType);
		input.FollowUp = Pick(input.FollowUp, "due", "overdue", "scheduled", "none");
		input.PendingWith = Pick(input.PendingWith, "parent", "staff");
		input.DecisionStatus = Pick(input.DecisionStatus, "pending", "approved", "waitlisted", "rejected", "withdrawn");
		input.FinalizationStatus = Pick(input.FinalizationStatus, "pending", "finalized");
		input.ActivationStatus = Pick(input.ActivationStatus, "pending", "activated");
		input.DocumentSection = Pick(input.DocumentSection, "admissions", "setup");
		input.DocumentStatus = Pick(input.DocumentStatus, "missing", "pendingReview", "accepted", "replacementRequested", "waived");
		input.GroupBy = Pick(input.GroupBy, "day", "month") ?? "month";
		input.DateBy = input.ReportType switch
		{
			"Applications" => Pick(input.DateBy, "started", "submitted") ?? "started",
			"Decisions" => Pick(input.DateBy, "decision", "finalized") ?? "decision",
			_ => null
		};
		input.MaxResultCount = Math.Clamp(input.MaxResultCount, 1, 100);
	}

	public static (DateTime? Start, DateTime? EndExclusive) LocalWindow(AdmissionReportInput input) =>
		(input.From.HasValue ? StartOfDay(input.From.Value) : null, input.To.HasValue ? StartOfDay(input.To.Value.AddDays(1)) : null);

	internal static bool IsQueueMetric(string key) => key.StartsWith("Currently ", StringComparison.Ordinal);

	public static DateOnly LocalDate(DateTime utc) =>
		DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), SchoolZone));

	private static DateTime StartOfDay(DateOnly date) => TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), SchoolZone);

	private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

	private static string? Pick(string? value, params string[] allowed)
	{
		value = Clean(value);
		if (value == null || allowed.Contains(value, StringComparer.Ordinal)) return value;
		throw new BusinessException(InvalidCode);
	}
}
