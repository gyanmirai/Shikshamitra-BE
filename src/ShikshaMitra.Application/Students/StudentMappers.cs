using Riok.Mapperly.Abstractions;
using ShikshaMitra.Common;
using ShikshaMitra.Students.Attendance.Settings;
using ShikshaMitra.Students.Enrollments.Notes;
using ShikshaMitra.Students.Enrollments.Registrations;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Registration;
using ShikshaMitra.Students.StudentEnrollments.Settings;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentRecords;
using System.Collections.Generic;
using System.Linq;
using System;
using Volo.Abp.Mapperly;
using System.Runtime.CompilerServices;

namespace ShikshaMitra.Students;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EntranceExamSlotToEntranceExamSlotDtoMapper : MapperBase<EntranceExamSlot, EntranceExamSlotDto>
{
	public override EntranceExamSlotDto Map(EntranceExamSlot source) => Create(source);

	[MapProperty(nameof(EntranceExamSlot.StartDate), nameof(EntranceExamSlotDto.StartDateTime))]
	[MapProperty(nameof(EntranceExamSlot.EndDate), nameof(EntranceExamSlotDto.EndDateTime))]
	[MapPropertyFromSource(nameof(EntranceExamSlotDto.Duration), Use = nameof(MapDuration))]
	[MapperIgnoreTarget(nameof(EntranceExamSlotDto.EnrolledStudents))]
	[MapperIgnoreTarget(nameof(EntranceExamSlotDto.AvailableSeats))]
	private partial EntranceExamSlotDto Create(EntranceExamSlot source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EntranceExamSlot source, EntranceExamSlotDto destination);

	private static int MapDuration(EntranceExamSlot src) =>
		(int)(src.EndDate - src.StartDate).TotalMinutes;
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EntranceExamSlotToEntranceExamSlotDetailDtoMapper : MapperBase<EntranceExamSlot, EntranceExamSlotDetailDto>
{
	public override EntranceExamSlotDetailDto Map(EntranceExamSlot source) => Create(source);

	[MapProperty(nameof(EntranceExamSlot.CreationTime), nameof(EntranceExamSlotDetailDto.CreatedTime))]
	[MapProperty(nameof(EntranceExamSlot.LastModificationTime), nameof(EntranceExamSlotDetailDto.LastModifiedTime))]
	[MapProperty(nameof(EntranceExamSlot.StartDate), nameof(EntranceExamSlotDetailDto.StartDateTime))]
	[MapProperty(nameof(EntranceExamSlot.EndDate), nameof(EntranceExamSlotDetailDto.EndDateTime))]
	[MapPropertyFromSource(nameof(EntranceExamSlotDetailDto.Duration), Use = nameof(MapDuration))]
	[MapperIgnoreTarget(nameof(EntranceExamSlotDetailDto.EnrolledStudents))]
	[MapperIgnoreTarget(nameof(EntranceExamSlotDetailDto.AvailableSeats))]
	private partial EntranceExamSlotDetailDto Create(EntranceExamSlot source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EntranceExamSlot source, EntranceExamSlotDetailDto destination);

	private static int MapDuration(EntranceExamSlot src) =>
		(int)(src.EndDate - src.StartDate).TotalMinutes;
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EntranceExamSlotToAvailableExamSlotDtoMapper : MapperBase<EntranceExamSlot, AvailableExamSlotDto>
{
	public override AvailableExamSlotDto Map(EntranceExamSlot source) => Create(source);

	[MapProperty("StartDate.TimeOfDay", nameof(AvailableExamSlotDto.StartTime))]
	[MapProperty("EndDate.TimeOfDay", nameof(AvailableExamSlotDto.EndTime))]
	[MapProperty("StartDate.Date", nameof(AvailableExamSlotDto.Date))]
	[MapperIgnoreTarget(nameof(AvailableExamSlotDto.AvailableSeats))]
	[MapperIgnoreTarget(nameof(AvailableExamSlotDto.DisplayText))]
	private partial AvailableExamSlotDto Create(EntranceExamSlot source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EntranceExamSlot source, AvailableExamSlotDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class StudentLeaveTypeToStudentLeaveTypeDtoMapper : MapperBase<StudentLeaveType, StudentLeaveTypeDto>
{
	public override partial StudentLeaveTypeDto Map(StudentLeaveType source);

	public override partial void Map(StudentLeaveType source, StudentLeaveTypeDto destination);
}

public sealed class CreateUpdateStudentLeaveTypeDtoToStudentLeaveTypeMapper : MapperBase<CreateUpdateStudentLeaveTypeDto, StudentLeaveType>
{
	public override StudentLeaveType Map(CreateUpdateStudentLeaveTypeDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateStudentLeaveTypeDto source, StudentLeaveType destination)
	{
		SetLeaveTypeName(destination, source.LeaveTypeName);
		SetColor(destination, source.Color);
		SetIsActive(destination, source.IsActive);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_LeaveTypeName")]
	private static extern void SetLeaveTypeName(global::ShikshaMitra.Students.Attendance.Settings.StudentLeaveType destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Color")]
	private static extern void SetColor(global::ShikshaMitra.Students.Attendance.Settings.StudentLeaveType destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_IsActive")]
	private static extern void SetIsActive(global::ShikshaMitra.Students.Attendance.Settings.StudentLeaveType destination, bool value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern StudentLeaveType CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class StudentToStudentDtoMapper : MapperBase<Student, StudentDto>
{
	public override StudentDto Map(Student source) => Create(source);

	[MapProperty("AcademicYear.Name", nameof(StudentDto.AcademicYearName))]
	[MapPropertyFromSource(nameof(StudentDto.AcademicBoardName), Use = nameof(MapAcademicBoardName))]
	[MapProperty("AcademicMedium.Name", nameof(StudentDto.AcademicMediumName))]
	[MapPropertyFromSource(nameof(StudentDto.Standard), Use = nameof(MapStandard))]
	[MapProperty("Division.Name", nameof(StudentDto.Division))]
	[MapProperty(nameof(Student.Id), nameof(StudentDto.StudentId))]
	[MapPropertyFromSource(nameof(StudentDto.InquiryNo), Use = nameof(MapInquiryNo))]
	[MapPropertyFromSource(nameof(StudentDto.StudentName), Use = nameof(MapStudentName))]
	[MapPropertyFromSource(nameof(StudentDto.DateOfBirth), Use = nameof(MapDateOfBirth))]
	[MapPropertyFromSource(nameof(StudentDto.Age), Use = nameof(MapAge))]
	[MapPropertyFromSource(nameof(StudentDto.DateOfInquiry), Use = nameof(MapDateOfInquiry))]
	[MapPropertyFromSource(nameof(StudentDto.Gender), Use = nameof(MapGender))]
	[MapPropertyFromSource(nameof(StudentDto.Category), Use = nameof(MapCategory))]
	[MapPropertyFromSource(nameof(StudentDto.IsLibraryMember), Use = nameof(MapIsLibraryMember))]
	[MapPropertyFromSource(nameof(StudentDto.IsTransportMember), Use = nameof(MapIsTransportMember))]
	[MapPropertyFromSource(nameof(StudentDto.Address1), Use = nameof(MapAddress1))]
	[MapPropertyFromSource(nameof(StudentDto.Address2), Use = nameof(MapAddress2))]
	[MapPropertyFromSource(nameof(StudentDto.Address3), Use = nameof(MapAddress3))]
	[MapPropertyFromSource(nameof(StudentDto.City), Use = nameof(MapCity))]
	[MapPropertyFromSource(nameof(StudentDto.State), Use = nameof(MapState))]
	[MapPropertyFromSource(nameof(StudentDto.Country), Use = nameof(MapCountry))]
	[MapPropertyFromSource(nameof(StudentDto.PinCode), Use = nameof(MapPinCode))]
	[MapPropertyFromSource(nameof(StudentDto.Address), Use = nameof(MapAddress))]
	[MapPropertyFromSource(nameof(StudentDto.PrimaryContactNo), Use = nameof(MapPrimaryContactNo))]
	[MapPropertyFromSource(nameof(StudentDto.SecondaryContactNo), Use = nameof(MapSecondaryContactNo))]
	[MapPropertyFromSource(nameof(StudentDto.Email), Use = nameof(MapEmail))]
	[MapPropertyFromSource(nameof(StudentDto.PreviousSchool), Use = nameof(MapPreviousSchool))]
	[MapPropertyFromSource(nameof(StudentDto.InquiryPreferenceId), Use = nameof(MapInquiryPreferenceId))]
	[MapPropertyFromSource(nameof(StudentDto.InquiryPreference), Use = nameof(MapInquiryPreference))]
	[MapPropertyFromSource(nameof(StudentDto.FormNo), Use = nameof(MapFormNo))]
	[MapPropertyFromSource(nameof(StudentDto.NextReminderDate), Use = nameof(MapNextReminderDate))]
	[MapPropertyFromSource(nameof(StudentDto.InquiryStatus), Use = nameof(MapInquiryStatus))]
	[MapPropertyFromSource(nameof(StudentDto.Progress), Use = nameof(MapProgress))]
	[MapProperty(nameof(Student.Status), nameof(StudentDto.StudentEnrollmentState))]
	[MapPropertyFromSource(nameof(StudentDto.IsFeeStructureAssigned), Use = nameof(MapIsFeeStructureAssigned))]
	[MapperIgnoreTarget(nameof(StudentDto.Remarks))]
	[MapperIgnoreTarget(nameof(StudentDto.OperationalStatus))]
	[MapperIgnoreTarget(nameof(StudentDto.EntranceExamStatus))]
	[MapperIgnoreTarget(nameof(StudentDto.EntranceExamStatusDisplay))]
	[MapperIgnoreTarget(nameof(StudentDto.HasPhoto))]
	[MapperIgnoreTarget(nameof(StudentDto.PhotoUrl))]
	[MapperIgnoreTarget(nameof(StudentDto.RequiredDocumentsCount))]
	[MapperIgnoreTarget(nameof(StudentDto.UploadedDocumentsCount))]
	[MapPropertyFromSource(nameof(StudentDto.StandardId), Use = nameof(MapStandardId))]
	private partial StudentDto Create(Student source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Student source, StudentDto destination);

	private static string? MapAcademicBoardName(Student src) =>
		src.AcademicBoard?.Type.ToString();

	private static string MapInquiryNo(Student src) =>
		(src.AdditionalDetail != null ? src.AdditionalDetail.InquiryNo : null)!;

	private static string MapStudentName(Student src) =>
		$"{src.FirstName} {src.MiddleName} {src.LastName}".Trim();

	private static DateTimeOffset? MapDateOfBirth(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.DateOfBirth : null;

	private static bool MapIsFeeStructureAssigned(Student source) => source.FeeStructureId.HasValue;

	private static string? MapAge(Student src) =>
		StudentAge.Format(src.AdditionalDetail?.DateOfBirth);

	private static DateTimeOffset? MapDateOfInquiry(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.DateOfInquiry : null;

	private static GenderEnum? MapGender(Student src) =>
		src.AdditionalDetail != null && src.AdditionalDetail.Gender.HasValue ? src.AdditionalDetail.Gender : null;

	private static ShikshaMitra.Students.StudentEnrollments.Registration.Category? MapCategory(Student src) =>
		src.AdditionalDetail != null && src.AdditionalDetail.Category != Category.General ? src.AdditionalDetail.Category : Category.General;

	private static bool MapIsLibraryMember(Student src) =>
		src.AdditionalDetail != null && src.AdditionalDetail.IsLibraryMember == true;

	private static bool MapIsTransportMember(Student src) =>
		src.AdditionalDetail != null && src.AdditionalDetail.IsTransportMember == true;

	private static string? MapAddress1(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.Address1 : null;

	private static string? MapAddress2(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.Address2 : null;

	private static string? MapAddress3(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.Address3 : null;

	private static string? MapCity(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.City : null;

	private static ShikshaMitra.Common.State? MapState(Student src) =>
		src.ContactDetail != null && src.ContactDetail.State != null ? src.ContactDetail.State : null;

	private static ShikshaMitra.Common.Country? MapCountry(Student src) =>
		src.ContactDetail != null && src.ContactDetail.Country != null ? src.ContactDetail.Country : null;

	private static string? MapPinCode(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.Pincode : null;

	private static string? MapAddress(Student source)
	{
		if (source.ContactDetail is not { } contact)
			return null;

		string?[] parts = [contact.Address1, contact.Address2, contact.Address3, contact.City,
			contact.State?.Name, contact.Country?.Name];
		return string.Join(", ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
	}

	private static string? MapPrimaryContactNo(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.PrimaryContactNo : null;

	private static string? MapSecondaryContactNo(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.SecondaryContactNo : null;

	private static string? MapEmail(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.Email : null;

	private static string? MapPreviousSchool(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.PreviousSchool : null;

	private static Guid? MapInquiryPreferenceId(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.InquiryPreferenceId : null;

	private static string? MapInquiryPreference(Student src) =>
		src.AdditionalDetail != null && src.AdditionalDetail.InquiryPreference != null ? src.AdditionalDetail.InquiryPreference.PreferenceName : null;

	private static string? MapFormNo(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.RegistrationFormNo : null;

	private static DateTimeOffset? MapNextReminderDate(Student src) =>
		src.Notes.OrderByDescending(note => note.CreationTime).FirstOrDefault()?.NextReminderDate;

	private static NoteStatusEnum MapInquiryStatus(Student src) =>
		src.Notes.OrderByDescending(note => note.CreationTime).FirstOrDefault()?.Status ?? default;

	private static double MapProgress(Student src) =>
		src.AdditionalDetail != null ? ((double)src.AdditionalDetail.StudentRegistrationState / (Enum.GetValues<StudentRegistrationStateEnum>().Length - 1))*100 : 0;

	private static Guid MapStandardId(Student source) => source.StandardId.GetValueOrDefault();

	private static string MapStandard(Student source) => (source.Standard?.Name)!;
}

public class NullableDateOfBirthToStringMapper : MapperBase<DateTimeOffset?, string>
{
	public override string Map(DateTimeOffset? source) => source?.ToString()!;

	public override void Map(DateTimeOffset? source, string destination) { }
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class StudentToStudentGeneralDetailsDtoMapper : MapperBase<Student, StudentGeneralDetailsDto>
{
	public override StudentGeneralDetailsDto Map(Student source) => Create(source);

	[MapProperty(nameof(Student.Id), nameof(StudentGeneralDetailsDto.StudentId))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.FormNo), Use = nameof(MapFormNo))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.DateOfBirth), Use = nameof(MapDateOfBirth))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.Gender), Use = nameof(MapGender))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.Address1), Use = nameof(MapAddress1))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.Address2), Use = nameof(MapAddress2))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.Address3), Use = nameof(MapAddress3))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.City), Use = nameof(MapCity))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.State), Use = nameof(MapState))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.Country), Use = nameof(MapCountry))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.Pincode), Use = nameof(MapPincode))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.PrimaryContactNo), Use = nameof(MapPrimaryContactNo))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.SecondaryContactNo), Use = nameof(MapSecondaryContactNo))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.Email), Use = nameof(MapEmail))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.PreviousSchool), Use = nameof(MapPreviousSchool))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.AdharNo), Use = nameof(MapAdharNo))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.ApparId), Use = nameof(MapApparId))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.PanNo), Use = nameof(MapPanNo))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.InquiryPreferenceId), Use = nameof(MapInquiryPreferenceId))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.InquiryPreference), Use = nameof(MapInquiryPreference))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.Religion), Use = nameof(MapReligion))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.FamilyCast), Use = nameof(MapFamilyCast))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.CastCategory), Use = nameof(MapCastCategory))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.Nationality), Use = nameof(MapNationality))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.BirthPlace), Use = nameof(MapBirthPlace))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.MotherTongue), Use = nameof(MapMotherTongue))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.LastClassPassed), Use = nameof(MapLastClassPassed))]
	[MapperIgnoreTarget(nameof(StudentGeneralDetailsDto.AadhaarMasked))]
	[MapperIgnoreTarget(nameof(StudentGeneralDetailsDto.AadhaarVerificationStatus))]
	[MapperIgnoreTarget(nameof(StudentGeneralDetailsDto.ApaarConsentStatus))]
	[MapperIgnoreTarget(nameof(StudentGeneralDetailsDto.ApaarVerificationStatus))]
	[MapperIgnoreTarget(nameof(StudentGeneralDetailsDto.PennNo))]
	[MapperIgnoreTarget(nameof(StudentGeneralDetailsDto.UdiseStudentCode))]
	[MapperIgnoreTarget(nameof(StudentGeneralDetailsDto.UdiseSyncStatus))]
	[MapperIgnoreTarget(nameof(StudentGeneralDetailsDto.RteStatus))]
	[MapperIgnoreTarget(nameof(StudentGeneralDetailsDto.ScholarshipStatus))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.AcademicYearId), Use = nameof(MapAcademicYearId))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.AcademicBoardId), Use = nameof(MapAcademicBoardId))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.StandardId), Use = nameof(MapStandardId))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.FirstName), Use = nameof(MapFirstName))]
	[MapPropertyFromSource(nameof(StudentGeneralDetailsDto.LastName), Use = nameof(MapLastName))]
	private partial StudentGeneralDetailsDto Create(Student source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Student source, StudentGeneralDetailsDto destination);

	private static string? MapFormNo(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.RegistrationFormNo : null;

	private static DateTimeOffset MapDateOfBirth(Student src) =>
		(src.AdditionalDetail != null ? src.AdditionalDetail.DateOfBirth : null) ?? default;

	private static GenderEnum MapGender(Student src) =>
		(src.AdditionalDetail != null && src.AdditionalDetail.Gender.HasValue ? src.AdditionalDetail.Gender : null) ?? default;

	private static string? MapAddress1(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.Address1 : null;

	private static string? MapAddress2(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.Address2 : null;

	private static string? MapAddress3(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.Address3 : null;

	private static string? MapCity(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.City : null;

	private static ShikshaMitra.Common.State? MapState(Student src) =>
		src.ContactDetail != null && src.ContactDetail.State != null ? src.ContactDetail.State : null;

	private static ShikshaMitra.Common.Country? MapCountry(Student src) =>
		src.ContactDetail != null && src.ContactDetail.Country != null ? src.ContactDetail.Country : null;

	private static string? MapPincode(Student src) =>
		src.ContactDetail != null && src.ContactDetail.Pincode != null ? src.ContactDetail.Pincode : null;

	private static string? MapPrimaryContactNo(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.PrimaryContactNo : null;

	private static string? MapSecondaryContactNo(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.SecondaryContactNo : null;

	private static string? MapEmail(Student src) =>
		src.ContactDetail != null ? src.ContactDetail.Email : null;

	private static string? MapPreviousSchool(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.PreviousSchool : null;

	private static string? MapAdharNo(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.AdharNo : null;

	private static string? MapApparId(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.ApparId : null;

	private static string? MapPanNo(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.PanNo : null;

	private static Guid? MapInquiryPreferenceId(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.InquiryPreferenceId : null;

	private static string? MapInquiryPreference(Student src) =>
		src.AdditionalDetail != null && src.AdditionalDetail.InquiryPreference != null ? src.AdditionalDetail.InquiryPreference.PreferenceName : null;

	private static ReligionEnum? MapReligion(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.Religion : null;

	private static string? MapFamilyCast(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.FamilyCast : null;

	private static CastCategoryEnum? MapCastCategory(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.CastCategory : null;

	private static string? MapNationality(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.Nationality : null;

	private static string? MapBirthPlace(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.BirthPlace : null;

	private static MotherTongueEnum? MapMotherTongue(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.MotherTongue : null;

	private static string? MapLastClassPassed(Student src) =>
		src.AdditionalDetail != null ? src.AdditionalDetail.LastClassPassed : null;

	private static Guid MapAcademicYearId(Student source) => source.AcademicYearId.GetValueOrDefault();

	private static Guid MapAcademicBoardId(Student source) => source.AcademicBoardId.GetValueOrDefault();

	private static Guid MapStandardId(Student source) => source.StandardId.GetValueOrDefault();

	private static string MapFirstName(Student source) => source.FirstName!;

	private static string MapLastName(Student source) => source.LastName!;
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class StudentNoteToStudentNoteDtoMapper : MapperBase<StudentNote, StudentNoteDto>
{
	public override StudentNoteDto Map(StudentNote source) => Create(source);

	[MapperIgnoreTarget(nameof(StudentNoteDto.CreatorName))]
	private partial StudentNoteDto Create(StudentNote source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(StudentNote source, StudentNoteDto destination);
}

public sealed class CreateUpdateStudentNoteDtoToStudentNoteMapper : MapperBase<CreateUpdateStudentNoteDto, StudentNote>
{
	public override StudentNote Map(CreateUpdateStudentNoteDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateStudentNoteDto source, StudentNote destination)
	{
		SetNote(destination, source.Note);
		SetNextReminderDate(destination, source.NextReminderDate);
		SetStatus(destination, source.Status);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Note")]
	private static extern void SetNote(global::ShikshaMitra.Students.StudentNote destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_NextReminderDate")]
	private static extern void SetNextReminderDate(global::ShikshaMitra.Students.StudentNote destination, DateTimeOffset value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Status")]
	private static extern void SetStatus(global::ShikshaMitra.Students.StudentNote destination, global::ShikshaMitra.Students.NoteStatusEnum value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern StudentNote CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class StudentStatusHistoryToStudentStatusHistoryDtoMapper : MapperBase<StudentStatusHistory, StudentStatusHistoryDto>
{
	public override StudentStatusHistoryDto Map(StudentStatusHistory source) => Create(source);

	[MapPropertyFromSource(nameof(StudentStatusHistoryDto.OperationalStatus), Use = nameof(MapOperationalStatus))]
	private partial StudentStatusHistoryDto Create(StudentStatusHistory source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(StudentStatusHistory source, StudentStatusHistoryDto destination);

	private static ShikshaMitra.Students.StudentRecords.StudentStatus MapOperationalStatus(StudentStatusHistory src) =>
		src.ToStatus == StudentLifeCycleStatusEnum.Enrolled ? StudentStatus.Active : src.ToStatus == StudentLifeCycleStatusEnum.InActive ? StudentStatus.Inactive : StudentStatus.Left;
}
