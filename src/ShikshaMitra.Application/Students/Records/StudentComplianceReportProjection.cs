using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using ShikshaMitra.Students.Compliance;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;

namespace ShikshaMitra.Students.Records;

internal sealed class StudentComplianceReportRow
{
	public Guid StudentId { get; set; }
	public Guid? ProfileYearId { get; set; }
	public Guid? StandardId { get; set; }
	public Guid? DivisionId { get; set; }
	public string Name { get; set; } = "";
	public string? GrNumber { get; set; }
	public int? GrNo { get; set; }
	public EducationBoardType? Board { get; set; }
	public string? Medium { get; set; }
	public string? Class { get; set; }
	public string? Division { get; set; }
	public bool HasCompliance { get; set; }
	public string? AadhaarLast4 { get; set; }
	public IdentityVerificationStatus AadhaarStatus { get; set; }
	public string? ApaarId { get; set; }
	public IdentityVerificationStatus ApaarStatus { get; set; }
	public ConsentStatus Consent { get; set; }
	public string? Pen { get; set; }
	public string? UdiseCode { get; set; }
	public UdiseSyncStatus UdiseStatus { get; set; }
	public DateTimeOffset? UdiseExported { get; set; }
	public bool Rte { get; set; }
	public ScholarshipStatus Scholarship { get; set; }
	public string? Scheme { get; set; }
	public string? Application { get; set; }
	public string? CasteCertificate { get; set; }
	public IdentityVerificationStatus CasteStatus { get; set; }
}

internal static class StudentComplianceReportProjection
{
	public static List<string> Columns(string type, bool enhanced = false)
	{
		if (enhanced)
		{
			return type switch
			{
				"EligibilityTracking" => ["GR Number", "Student", "Class", "Division", "RTE Status", "Scholarship Scheme", "Scholarship Status",
					"Application Number (Masked)", "Caste Certificate (Masked)", "Caste Certificate Verification"],
				"IdentityExceptions" => ["GR Number", "Student", "Class", "Division", "Aadhaar (Masked)", "Aadhaar Verification",
					"APAAR (Masked)", "APAAR Verification", "APAAR Consent", "Issues", "Issue Count"],
				_ => ["GR Number", "Student", "Board", "Medium", "Class", "Division", "Aadhaar (Masked)", "Aadhaar Verification",
					"APAAR (Masked)", "APAAR Verification", "APAAR Consent", "PEN (Masked)", "UDISE Code (Masked)", "UDISE Sync Status", "Last UDISE Export"]
			};
		}
		var columns = new List<string> { "Student", "GR number", "Board", "Medium", "Class", "Division" };
		if (type == "EligibilityTracking")
			columns.AddRange(["RTE recorded", "Scholarship status", "Scholarship scheme", "Scholarship application (masked)", "Caste certificate (masked)", "Caste certificate verification"]);
		else
		{
			columns.AddRange(["Aadhaar (masked)", "Aadhaar verification", "APAAR (masked)", "APAAR consent", "APAAR verification"]);
			if (type != "IdentityExceptions")
				columns.AddRange(["PEN (masked)", "UDISE code (masked)", "UDISE sync status", "Last UDISE export"]);
		}
		return columns;
	}

	public static Dictionary<string, string?> Project(StudentComplianceReportRow row, string type, bool hideIdentity, bool hideCompliance, bool enhanced = false)
	{
		if (enhanced) return ProjectEnhanced(row, type, hideIdentity, hideCompliance);
		var result = new Dictionary<string, string?>
		{
			["Student"] = hideIdentity ? "Restricted student" : row.Name.Trim(),
			["GR number"] = hideIdentity ? "Restricted" : row.GrNumber ?? row.GrNo?.ToString(),
			["Board"] = hideIdentity ? "Restricted" : row.Board?.ToString(),
			["Medium"] = hideIdentity ? "Restricted" : row.Medium,
			["Class"] = hideIdentity ? "Restricted" : row.Class,
			["Division"] = hideIdentity ? "Restricted" : row.Division
		};
		if (type == "EligibilityTracking")
		{
			result["RTE recorded"] = row.HasCompliance ? row.Rte ? "Yes" : "No" : "Not recorded";
			result["Scholarship status"] = row.HasCompliance ? row.Scholarship.ToString() : "Not recorded";
			result["Scholarship scheme"] = row.Scheme;
			result["Scholarship application (masked)"] = Mask(row.Application);
			result["Caste certificate (masked)"] = Mask(row.CasteCertificate);
			result["Caste certificate verification"] = row.CasteStatus.ToString();
		}
		else
		{
			result["Aadhaar (masked)"] = string.IsNullOrWhiteSpace(row.AadhaarLast4) ? null : $"XXXX-XXXX-{row.AadhaarLast4}";
			result["Aadhaar verification"] = row.AadhaarStatus.ToString();
			result["APAAR (masked)"] = Mask(row.ApaarId);
			result["APAAR consent"] = row.Consent.ToString();
			result["APAAR verification"] = row.ApaarStatus.ToString();
			if (type != "IdentityExceptions")
			{
				result["PEN (masked)"] = Mask(row.Pen);
				result["UDISE code (masked)"] = Mask(row.UdiseCode);
				result["UDISE sync status"] = row.UdiseStatus.ToString();
				result["Last UDISE export"] = row.UdiseExported?.ToString("O");
			}
		}
		if (hideCompliance)
			foreach (var column in Columns(type).GetRange(6, Columns(type).Count - 6)) result[column] = "Restricted";
		return result;
	}

	private static Dictionary<string, string?> ProjectEnhanced(StudentComplianceReportRow row, string type, bool hideIdentity, bool hideCompliance)
	{
		var placement = type is "UdiseBaseline" or "GujaratCompliance";
		var result = new Dictionary<string, string?>
		{
			["GR Number"] = hideIdentity ? "Restricted" : row.GrNumber ?? row.GrNo?.ToString(CultureInfo.InvariantCulture),
			["Student"] = hideIdentity ? "Restricted student" : row.Name.Trim(),
			["Class"] = hideIdentity ? "Restricted" : row.Class ?? "Unassigned class",
			["Division"] = hideIdentity ? "Restricted" : row.Division ?? "Unassigned division"
		};
		if (placement)
		{
			result["Board"] = hideIdentity ? "Restricted" : row.Board is { } board ? EducationBoardNames.DisplayName(board) : "Unassigned board";
			result["Medium"] = hideIdentity ? "Restricted" : row.Medium ?? "Unassigned medium";
		}
		if (hideCompliance)
		{
			foreach (var column in Columns(type, true))
				if (!result.ContainsKey(column)) result[column] = "Restricted";
			return result;
		}
		if (type == "EligibilityTracking")
		{
			result["RTE Status"] = row.HasCompliance ? row.Rte ? "Yes" : "No" : "Not Recorded";
			result["Scholarship Scheme"] = row.Scheme;
			result["Scholarship Status"] = row.HasCompliance ? Display(row.Scholarship) : "Not Recorded";
			result["Application Number (Masked)"] = Mask(row.Application);
			result["Caste Certificate (Masked)"] = Mask(row.CasteCertificate);
			result["Caste Certificate Verification"] = Display(row.CasteStatus);
			return result;
		}
		result["Aadhaar (Masked)"] = string.IsNullOrWhiteSpace(row.AadhaarLast4) ? null : row.AadhaarLast4.Length > 4 ? Mask(row.AadhaarLast4) : $"XXXX-XXXX-{row.AadhaarLast4}";
		result["Aadhaar Verification"] = Display(row.AadhaarStatus);
		result["APAAR (Masked)"] = Mask(row.ApaarId);
		result["APAAR Verification"] = Display(row.ApaarStatus);
		result["APAAR Consent"] = Display(row.Consent);
		if (placement)
		{
			result["PEN (Masked)"] = Mask(row.Pen);
			result["UDISE Code (Masked)"] = Mask(row.UdiseCode);
			result["UDISE Sync Status"] = Display(row.UdiseStatus);
			result["Last UDISE Export"] = row.UdiseExported?.ToOffset(TimeSpan.FromMinutes(StudentBirthdayOccurrences.SchoolDateOffsetMinutes)).ToString("O");
		}
		else
		{
			var issues = new List<string>();
			if (!row.HasCompliance) issues.Add("Missing compliance record");
			if (row.AadhaarStatus != IdentityVerificationStatus.Verified) issues.Add($"Aadhaar: {Display(row.AadhaarStatus)}");
			if (row.ApaarStatus != IdentityVerificationStatus.Verified) issues.Add($"APAAR: {Display(row.ApaarStatus)}");
			if (row.Consent != ConsentStatus.Granted) issues.Add($"APAAR consent: {Display(row.Consent)}");
			result["Issues"] = string.Join(", ", issues);
			result["Issue Count"] = issues.Count.ToString(CultureInfo.InvariantCulture);
		}
		return result;
	}

	private static string Display<T>(T status) where T : struct, Enum => Regex.Replace(status.ToString(), "([a-z])([A-Z])", "$1 $2");

	private static string? Mask(string? value) => string.IsNullOrWhiteSpace(value) ? null :
		value.Length <= 4 ? "XXXX" : $"XXXX-{value[^4..]}";
}
