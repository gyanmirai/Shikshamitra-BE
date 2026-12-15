using System;
using Volo.Abp;

namespace ShikshaMitra.Students.Records;

internal static class StudentOperationalReportTypes
{
	internal const string AddressLabels = "AddressLabels";
	internal const string DetailForm = "StudentDetailForm";
	internal const string Register = "StudentRegister";
	internal const string RegisterWithAddress = "StudentRegisterWithAddress";
	internal const string NewAdmissions = "NewStudentAdmissions";
	internal const string AdmissionCategory = "AdmissionCategoryList";
	internal const string Verification = "StudentDataVerification";

	internal static bool IsRecordsReport(string type) =>
		type is AddressLabels or DetailForm or Register or RegisterWithAddress or Verification;

	internal static bool IsAdmissionReport(string type) => type is NewAdmissions or AdmissionCategory;

	internal static void Validate(StudentRecordReportInput input)
	{
		var type = input.ReportType;
		if (!IsRecordsReport(type) && !IsAdmissionReport(type))
		{
			if (input.AdmissionFrom.HasValue || input.AdmissionTo.HasValue || input.AdmissionTrack != null)
				throw Invalid();
			return;
		}

		if (input.AcademicYearId is not Guid year || year == Guid.Empty || input.Status != null ||
			input.BoardId == Guid.Empty || input.MediumId == Guid.Empty || input.StandardId == Guid.Empty || input.DivisionId == Guid.Empty ||
			(type == DetailForm ? input.StudentId is null || input.StudentId == Guid.Empty : input.StudentId.HasValue))
			throw Invalid();

		if (type == NewAdmissions)
		{
			if (input.AdmissionFrom is not { } from || input.AdmissionTo is not { } to ||
				from > to || from == DateOnly.MinValue || to == DateOnly.MaxValue)
				throw Invalid();
		}
		else if (input.AdmissionFrom.HasValue || input.AdmissionTo.HasValue)
			throw Invalid();

		if (input.AdmissionTrack != null && (type != AdmissionCategory ||
			input.AdmissionTrack is not ("General" or "Rte" or "Management" or "Staff" or "NotRecorded")))
			throw Invalid();
	}

	private static BusinessException Invalid() => new("Students:Records:InvalidReport");
}
