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
		if (input.InquiryFilters != null)
		{
			if (input.ReportType != "Inquiry") throw new BusinessException(InvalidCode);
			NormalizeInquiryFilters(input.InquiryFilters);
		}
		if (input.ApplicationFilters is { } applications)
		{
			if (input.ReportType != "Applications") throw new BusinessException(InvalidCode);
			NormalizeScope(applications);
			applications.Statuses = NormalizeChoices(applications.Statuses, value => Enum.IsDefined((AdmissionApplicationStatus)value));
			applications.PendingWith = NormalizeChoices(applications.PendingWith, value => value is "parent" or "staff", StringComparer.Ordinal);
			applications.DateFields = NormalizeChoices(applications.DateFields, value => value is "started" or "submitted", StringComparer.Ordinal);
			applications.StageNames = NormalizeChoices(applications.StageNames,
				value => !string.IsNullOrWhiteSpace(value) && value.Length <= 256, StringComparer.Ordinal);
		}
		if (input.DecisionFilters is { } decisions)
		{
			if (input.ReportType != "Decisions") throw new BusinessException(InvalidCode);
			NormalizeScope(decisions);
			decisions.Outcomes = NormalizeChoices(decisions.Outcomes,
				value => value is "pending" or "approved" or "waitlisted" or "rejected" or "withdrawn", StringComparer.Ordinal);
			decisions.FinalizationStatuses = NormalizeChoices(decisions.FinalizationStatuses,
				value => value is "pending" or "finalized", StringComparer.Ordinal);
			decisions.ActivationStatuses = NormalizeChoices(decisions.ActivationStatuses,
				value => value is "pending" or "activated", StringComparer.Ordinal);
			decisions.DateFields = NormalizeChoices(decisions.DateFields,
				value => value is "decision" or "finalized", StringComparer.Ordinal);
			decisions.Queue = Pick(decisions.Queue, "decision", "finalization", "activation");
		}
		if (input.DocumentFilters is { } documents)
		{
			if (input.ReportType != "Documents") throw new BusinessException(InvalidCode);
			NormalizeScope(documents);
			documents.DocumentTypes = NormalizeChoices(documents.DocumentTypes,
				value => !string.IsNullOrWhiteSpace(value) && value.Length <= 256, StringComparer.Ordinal);
			documents.Statuses = NormalizeChoices(documents.Statuses,
				value => value is "missing" or "missingRequired" or "missingOptional" or "pendingReview" or "accepted" or "replacementRequested" or "waived", StringComparer.Ordinal);
			documents.Requirements = NormalizeChoices(documents.Requirements,
				value => value is "required" or "optional", StringComparer.Ordinal);
		}
		if (input.OverviewFilters is { } overview)
		{
			if (input.ReportType != "Overview") throw new BusinessException(InvalidCode);
			NormalizeScope(overview);
		}
		input.PendingWith = Pick(input.PendingWith, "parent", "staff");
		input.DecisionStatus = Pick(input.DecisionStatus, "pending", "approved", "waitlisted", "rejected", "withdrawn");
		input.FinalizationStatus = Pick(input.FinalizationStatus, "pending", "finalized");
		input.ActivationStatus = Pick(input.ActivationStatus, "pending", "activated");
		input.DocumentSection = Pick(input.DocumentSection, "admissions", "setup");
		input.DocumentStatus = Pick(input.DocumentStatus, "missing", "pendingReview", "accepted", "replacementRequested", "waived");
		input.GroupBy = Pick(input.GroupBy, "day", "week", "month") ??
			(input.OverviewFilters != null ? "week" : "month");
		input.DateBy = input.ReportType switch
		{
			"Applications" => Pick(input.DateBy, "started", "submitted") ?? "started",
			"Decisions" => Pick(input.DateBy, "decision", "finalized") ?? "decision",
			_ => null
		};
		input.MaxResultCount = Math.Clamp(input.MaxResultCount, 1, 100);
	}

	private static void NormalizeInquiryFilters(AdmissionInquiryReportFilters filters)
	{
		NormalizeScope(filters);
		filters.HandlerIds = NormalizeChoices(filters.HandlerIds, id => id != Guid.Empty);
		filters.FollowUpActorIds = NormalizeChoices(filters.FollowUpActorIds, id => id != Guid.Empty);
		filters.Sources = NormalizeChoices(filters.Sources, value => Enum.IsDefined((AdmissionInquirySource)value));
		filters.InquiryStatuses = NormalizeChoices(filters.InquiryStatuses, value => Enum.IsDefined((AdmissionInquiryStatus)value));
		filters.FollowUps = NormalizeChoices(filters.FollowUps, value => value is "due" or "overdue" or "scheduled" or "none", StringComparer.Ordinal);
	}

	private static void NormalizeScope(AdmissionReportScopeFilters filters)
	{
		filters.CycleIds = NormalizeChoices(filters.CycleIds, id => id != Guid.Empty);
		filters.BoardIds = NormalizeChoices(filters.BoardIds, id => id != Guid.Empty);
		filters.MediumIds = NormalizeChoices(filters.MediumIds, id => id != Guid.Empty);
		filters.StandardIds = NormalizeChoices(filters.StandardIds, id => id != Guid.Empty);
		filters.OfferingIds = NormalizeChoices(filters.OfferingIds, id => id != Guid.Empty);
		filters.Tracks = NormalizeChoices(filters.Tracks, value => Enum.IsDefined((AdmissionTrack)value));
	}

	internal static T[] Selected<T>(T[]? values, T? legacy) where T : struct =>
		values ?? (legacy is T value ? [value] : []);

	private static T[]? NormalizeChoices<T>(T[]? values, Func<T, bool> isValid, System.Collections.Generic.IComparer<T>? comparer = null)
	{
		if (values == null) return null;
		if (values.Any(value => !isValid(value))) throw new BusinessException(InvalidCode);
		return values.Distinct().Order(comparer).ToArray();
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
