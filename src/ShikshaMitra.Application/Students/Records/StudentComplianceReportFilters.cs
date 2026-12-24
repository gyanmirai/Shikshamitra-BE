using System;
using System.Linq;
using ShikshaMitra.Students.Compliance;

namespace ShikshaMitra.Students.Records;

internal static class StudentComplianceReportFilters
{
	internal static bool HasSensitiveFilters(StudentListReportFilters? filters) => filters != null &&
		(filters.AadhaarStatuses is { Length: > 0 } || filters.ApaarStatuses is { Length: > 0 } ||
			filters.ApaarConsentStatuses is { Length: > 0 } || filters.UdiseStatuses is { Length: > 0 } ||
			filters.PenAvailability is { Length: > 0 } || filters.UdiseCodeAvailability is { Length: > 0 } ||
			filters.ComplianceMissingFields is { Length: > 0 } || filters.IdentityIssueTypes is { Length: > 0 } ||
			filters.RteStatuses is { Length: > 0 } || filters.ScholarshipStatuses is { Length: > 0 } ||
			filters.CasteCertificateStatuses is { Length: > 0 } || filters.LastUdiseExportFrom.HasValue || filters.LastUdiseExportTo.HasValue);

	internal static IQueryable<StudentComplianceReportRow> Apply(IQueryable<StudentComplianceReportRow> rows, StudentListReportFilters filters)
	{
		if (filters.AadhaarStatuses is { Length: > 0 } aadhaar)
		{
			var values = aadhaar.Select(Enum.Parse<IdentityVerificationStatus>).ToArray();
			rows = rows.Where(row => Enumerable.Contains(values, row.AadhaarStatus));
		}
		if (filters.ApaarStatuses is { Length: > 0 } apaar)
		{
			var values = apaar.Select(Enum.Parse<IdentityVerificationStatus>).ToArray();
			rows = rows.Where(row => Enumerable.Contains(values, row.ApaarStatus));
		}
		if (filters.ApaarConsentStatuses is { Length: > 0 } consent)
		{
			var values = consent.Select(Enum.Parse<ConsentStatus>).ToArray();
			rows = rows.Where(row => Enumerable.Contains(values, row.Consent));
		}
		if (filters.UdiseStatuses is { Length: > 0 } udise)
		{
			var values = udise.Select(Enum.Parse<UdiseSyncStatus>).ToArray();
			rows = rows.Where(row => Enumerable.Contains(values, row.UdiseStatus));
		}
		if (filters.PenAvailability is { Length: > 0 } pen)
		{
			var recorded = pen.Contains("Recorded");
			var missing = pen.Contains("Missing");
			rows = rows.Where(row => string.IsNullOrWhiteSpace(row.Pen) ? missing : recorded);
		}
		if (filters.UdiseCodeAvailability is { Length: > 0 } code)
		{
			var recorded = code.Contains("Recorded");
			var missing = code.Contains("Missing");
			rows = rows.Where(row => string.IsNullOrWhiteSpace(row.UdiseCode) ? missing : recorded);
		}
		if (filters.LastUdiseExportFrom is { } from)
		{
			var start = SchoolMidnight(from);
			rows = rows.Where(row => row.UdiseExported.HasValue && row.UdiseExported.Value.UtcDateTime >= start);
		}
		if (filters.LastUdiseExportTo is { } to)
		{
			var end = SchoolMidnight(to.AddDays(1));
			rows = rows.Where(row => row.UdiseExported.HasValue && row.UdiseExported.Value.UtcDateTime < end);
		}
		if (filters.ComplianceMissingFields is { Length: > 0 } fields)
		{
			var record = fields.Contains("MissingRecord");
			var missingAadhaar = fields.Contains("Aadhaar");
			var missingApaar = fields.Contains("Apaar");
			var missingPen = fields.Contains("Pen");
			var missingUdise = fields.Contains("UdiseCode");
			rows = rows.Where(row => record && !row.HasCompliance || missingAadhaar && string.IsNullOrWhiteSpace(row.AadhaarLast4) ||
				missingApaar && string.IsNullOrWhiteSpace(row.ApaarId) || missingPen && string.IsNullOrWhiteSpace(row.Pen) ||
				missingUdise && string.IsNullOrWhiteSpace(row.UdiseCode));
		}
		if (filters.IdentityIssueTypes is { Length: > 0 } issues)
		{
			var record = issues.Contains("MissingRecord");
			var aadhaarIssue = issues.Contains("AadhaarVerification");
			var apaarIssue = issues.Contains("ApaarVerification");
			var consentIssue = issues.Contains("ApaarConsent");
			rows = rows.Where(row => record && !row.HasCompliance || aadhaarIssue && row.AadhaarStatus != IdentityVerificationStatus.Verified ||
				apaarIssue && row.ApaarStatus != IdentityVerificationStatus.Verified || consentIssue && row.Consent != ConsentStatus.Granted);
		}
		if (filters.RteStatuses is { Length: > 0 } rte)
		{
			var yes = rte.Contains("Yes");
			var no = rte.Contains("No");
			var missing = rte.Contains("NotRecorded");
			rows = rows.Where(row => !row.HasCompliance ? missing : row.Rte ? yes : no);
		}
		if (filters.ScholarshipStatuses is { Length: > 0 } scholarship)
		{
			var missing = scholarship.Contains("NotRecorded");
			var values = scholarship.Where(value => value != "NotRecorded").Select(Enum.Parse<ScholarshipStatus>).ToArray();
			rows = rows.Where(row => !row.HasCompliance ? missing : Enumerable.Contains(values, row.Scholarship));
		}
		if (filters.CasteCertificateStatuses is { Length: > 0 } caste)
		{
			var values = caste.Select(Enum.Parse<IdentityVerificationStatus>).ToArray();
			rows = rows.Where(row => Enumerable.Contains(values, row.CasteStatus));
		}
		return rows;
	}

	private static DateTime SchoolMidnight(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)
		.AddMinutes(-StudentBirthdayOccurrences.SchoolDateOffsetMinutes);
}
