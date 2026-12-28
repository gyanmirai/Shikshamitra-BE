using System;
using System.Linq;
using ShikshaMitra.Students.Compliance;
using Volo.Abp;

namespace ShikshaMitra.Students.Records;

internal static class StudentListReportCriteria
{
	internal static bool IsEnhanced(string type) => type is
		"DivisionStudentList" or "GrNumberStudentList" or "StudentContactList" or
		"AddressLabels" or "StudentDetailForm" or "StudentRegister" or "StudentRegisterWithAddress" or "NewStudentAdmissions" or
		"BirthdayWishList" or "LeftStudentList" or "DivisionStrength" or "AgeSummary" or "AgeStudentList" or
		"GenderStrength" or "GenderSummary" or "AdmissionCategoryList" or "StudentDataVerification" || StudentDemographicReportQueryService.IsDemographicDistribution(type) || StudentComplianceReportQueryService.IsComplianceReport(type);

	internal static Guid[] Selected(Guid[]? selected, Guid? legacy) => selected ?? (legacy.HasValue ? [legacy.Value] : []);

	internal static void Normalize(StudentRecordReportInput input)
	{
		if (input.ListFilters is not { } filters) return;
		if (!IsEnhanced(input.ReportType) || !filters.Enhanced) throw Invalid();
		filters.BoardIds = Scope(filters.BoardIds);
		filters.MediumIds = Scope(filters.MediumIds);
		filters.StandardIds = Scope(filters.StandardIds);
		filters.DivisionIds = Scope(filters.DivisionIds);
		filters.Genders = Choices(filters.Genders, input.ReportType is "DivisionStudentList" or "GenderStrength" or "GenderSummary" or "AgeStudentList", "Male", "Female", "Other", "NotRecorded");
		filters.RollNumberAvailability = Choices(filters.RollNumberAvailability, input.ReportType == "DivisionStudentList", "Assigned", "Missing");
		filters.GrNumberAvailability = Choices(filters.GrNumberAvailability, input.ReportType == "GrNumberStudentList", "Assigned", "Missing");
		filters.ContactAvailability = Choices(filters.ContactAvailability, input.ReportType == "StudentContactList", "Available", "Missing");
		filters.AddressAvailability = Choices(filters.AddressAvailability, input.ReportType is "AddressLabels" or "StudentRegisterWithAddress",
			"Local", "Permanent", "Missing");
		filters.Statuses = Choices(filters.Statuses, input.ReportType is "StudentRegister" or "StudentRegisterWithAddress",
			"Enrolled", "Inactive", "Left", "Transferred");
		filters.Sections = Choices(filters.Sections, input.ReportType == "StudentDetailForm", "Student details", "Placement", "Guardian", "Contact", "Address");
		filters.AdmissionTypes = input.ReportType == "AdmissionCategoryList"
			? Choices(filters.AdmissionTypes, true, "General", "Rte", "Management", "Staff", "NotRecorded")
			: Choices(filters.AdmissionTypes, input.ReportType == "NewStudentAdmissions", "General", "Rte", "Management", "Staff");
		filters.ExitTypes = Choices(filters.ExitTypes, input.ReportType == "LeftStudentList", "Withdraw", "Transfer", "Graduate");
		filters.CapacityStatuses = Choices(filters.CapacityStatuses, input.ReportType == "DivisionStrength", "Available", "Full", "OverCapacity", "Unassigned");
		if (filters.IncludeEmptyDivisions.HasValue && input.ReportType != "DivisionStrength") throw Invalid();
		var ageReport = input.ReportType is "AgeSummary" or "AgeStudentList";
		filters.BirthDateAvailability = Choices(filters.BirthDateAvailability, ageReport, "Recorded", "Missing");
		if ((filters.MinimumAge.HasValue || filters.MaximumAge.HasValue) && !ageReport ||
			filters.MinimumAge is < 0 or > 150 || filters.MaximumAge is < 0 or > 150 || filters.MinimumAge > filters.MaximumAge) throw Invalid();
		filters.VerificationIssues = Choices(filters.VerificationIssues, input.ReportType == "StudentDataVerification", "GrNumber", "BirthDate", "Division", "PrimaryPhone", "Gender", "RollNumber");
		var demographic = StudentDemographicReportQueryService.IsDemographicDistribution(input.ReportType);
		if (filters.ShowClassDivisionBreakdown.HasValue && !demographic) throw Invalid();
		var demographicValues = input.ReportType switch
		{
			"ReligionSummary" => Enum.GetNames<ReligionEnum>(),
			"CasteCategorySummary" => Enum.GetNames<CastCategoryEnum>(),
			"BloodGroupSummary" => new[] { "A+", "A-", "B+", "B-", "AB+", "AB-", "O+", "O-" },
			"MotherTongueSummary" => Enum.GetNames<MotherTongueEnum>().Select(value => value == nameof(MotherTongueEnum.Malyalam) ? "Malayalam" : value).ToArray(),
			_ => []
		};
		filters.DemographicValues = Choices(filters.DemographicValues, demographic, [.. demographicValues, "NotRecorded"]);
		var identity = input.ReportType is "UdiseBaseline" or "GujaratCompliance" or "IdentityExceptions";
		var udise = input.ReportType is "UdiseBaseline" or "GujaratCompliance";
		var benefits = input.ReportType == "EligibilityTracking";
		filters.AadhaarStatuses = Choices(filters.AadhaarStatuses, identity, Enum.GetNames<IdentityVerificationStatus>());
		filters.ApaarStatuses = Choices(filters.ApaarStatuses, identity, Enum.GetNames<IdentityVerificationStatus>());
		filters.ApaarConsentStatuses = Choices(filters.ApaarConsentStatuses, identity, Enum.GetNames<ConsentStatus>());
		filters.UdiseStatuses = Choices(filters.UdiseStatuses, udise, Enum.GetNames<UdiseSyncStatus>());
		filters.PenAvailability = Choices(filters.PenAvailability, input.ReportType == "UdiseBaseline", "Recorded", "Missing");
		filters.UdiseCodeAvailability = Choices(filters.UdiseCodeAvailability, input.ReportType == "UdiseBaseline", "Recorded", "Missing");
		filters.ComplianceMissingFields = Choices(filters.ComplianceMissingFields, input.ReportType == "GujaratCompliance", "MissingRecord", "Aadhaar", "Apaar", "Pen", "UdiseCode");
		filters.IdentityIssueTypes = Choices(filters.IdentityIssueTypes, input.ReportType == "IdentityExceptions", "MissingRecord", "AadhaarVerification", "ApaarVerification", "ApaarConsent");
		filters.RteStatuses = Choices(filters.RteStatuses, benefits, "Yes", "No", "NotRecorded");
		filters.ScholarshipStatuses = Choices(filters.ScholarshipStatuses, benefits, [.. Enum.GetNames<ScholarshipStatus>(), "NotRecorded"]);
		filters.CasteCertificateStatuses = Choices(filters.CasteCertificateStatuses, benefits, Enum.GetNames<IdentityVerificationStatus>());
		if ((filters.LastUdiseExportFrom.HasValue || filters.LastUdiseExportTo.HasValue) && input.ReportType != "UdiseBaseline" ||
			filters.LastUdiseExportFrom > filters.LastUdiseExportTo || filters.LastUdiseExportFrom == DateOnly.MinValue ||
			filters.LastUdiseExportTo == DateOnly.MaxValue || filters.LastUdiseExportTo == DateOnly.MinValue) throw Invalid();
	}

	private static Guid[]? Scope(Guid[]? values)
	{
		if (values == null) return null;
		if (values.Length > 100 || values.Any(value => value == Guid.Empty)) throw Invalid();
		return values.Distinct().Order().ToArray();
	}

	private static string[]? Choices(string[]? values, bool permitted, params string[] allowed)
	{
		if (values == null) return null;
		if (values.Length > allowed.Length || values.Length > 0 && !permitted ||
			values.Any(value => !allowed.Contains(value, StringComparer.Ordinal))) throw Invalid();
		return values.Distinct().Order(StringComparer.Ordinal).ToArray();
	}

	private static BusinessException Invalid() => new("Students:Records:InvalidReport");
}
