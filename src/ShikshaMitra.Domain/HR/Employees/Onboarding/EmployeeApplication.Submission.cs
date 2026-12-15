using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.Onboarding;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees.Onboarding;

public partial class EmployeeApplication
{
	public void Submit(
		DateTime submittedAt,
		EmployeeApplicationPersonalInfoSnapshot personalInfo,
		EmployeeApplicationFamilyInfoSnapshot? familyInfo,
		EmployeeApplicationAdditionalInfoSnapshot? additionalInfo,
		List<WorkExperience> workExperiences,
		EmployeeApplicationUploadMetadata? resume,
		EmployeeApplicationUploadMetadata? photo)
	{
		EnsureCanSubmit(submittedAt);

		PersonalInfo = Clone(personalInfo);
		FamilyInfo = Clone(familyInfo);
		AdditionalInfo = Clone(additionalInfo);

		SetCandidateIdentity(
			personalInfo.FirstName,
			personalInfo.MiddleName,
			personalInfo.LastName,
			personalInfo.Email,
			personalInfo.MobileNo,
			personalInfo.SecondaryMobileNo,
			personalInfo.Designation,
			DepartmentAppliedFor);

		DateOfBirth = personalInfo.DateOfBirth;
		Gender = personalInfo.Gender;
		Religion = personalInfo.Religion;
		CasteType = personalInfo.CasteType;
		FamilyCaste = personalInfo.FamilyCaste;
		MaritalStatus = personalInfo.MaritalStatus;
		BloodGroup = personalInfo.BloodGroup;
		QualificationSummary = personalInfo.Qualification;
		SkillsSummary = null;
		Address1 = personalInfo.Address1;
		Address2 = personalInfo.Address2;
		Address3 = personalInfo.Address3;
		Country = MapToCountry(personalInfo.Country);
		State = MapToState(personalInfo.State);
		City = personalInfo.City;
		PinCode = personalInfo.Pincode;
		WorkExperiences = workExperiences ?? [];

		if (resume != null)
		{
			ResumeBlobName = resume.BlobName;
			ResumeFileName = resume.FileName;
			ResumeContentType = resume.ContentType;
			ResumeSize = resume.Size;
		}
		else
		{
			ResumeBlobName = null;
			ResumeFileName = null;
			ResumeContentType = null;
			ResumeSize = null;
		}

		if (photo != null)
		{
			PhotoBlobName = photo.BlobName;
			PhotoFileName = photo.FileName;
			PhotoContentType = photo.ContentType;
			PhotoSize = photo.Size;
		}
		else
		{
			PhotoBlobName = null;
			PhotoFileName = null;
			PhotoContentType = null;
			PhotoSize = null;
		}

		SubmittedAt = submittedAt;
		Status = EmployeeApplicationStatus.Applied;
		StatusReason = null;
	}

	private void SetCandidateIdentity(
		string? firstName,
		string? middleName,
		string? lastName,
		string? email,
		string? mobileNo,
		string? secondaryMobileNo,
		string? positionAppliedFor,
		string? departmentAppliedFor)
	{
		FirstName = firstName?.Trim();
		MiddleName = middleName?.Trim();
		LastName = lastName?.Trim();
		Email = email?.Trim();
		MobileNo = mobileNo?.Trim();
		SecondaryMobileNo = secondaryMobileNo?.Trim();
		PositionAppliedFor = positionAppliedFor?.Trim();
		DepartmentAppliedFor = departmentAppliedFor?.Trim();
	}

	private static State? Clone(State? state) =>
		state == null ? null : new State(state.Name, state.IsoCode);

	private static Country? Clone(Country? country) =>
		country == null ? null : new Country(country.Name, country.IsoCode);

	private static EmployeeApplicationPersonalInfoSnapshot Clone(EmployeeApplicationPersonalInfoSnapshot value) =>
		new(
			value.FirstName,
			value.MiddleName,
			value.ShortName,
			value.LastName,
			value.Email,
			value.MobileNo,
			value.SecondaryMobileNo,
			value.DateOfBirth,
			value.Gender,
			value.Religion,
			value.CasteType,
			value.FamilyCaste,
			value.MaritalStatus,
			value.BloodGroup,
			value.IsTeaching,
			value.Department,
			value.Designation,
			value.Qualification,
			value.IdentificationMark1,
			value.Address1,
			value.Address2,
			value.Address3,
			Clone(value.Country),
			Clone(value.State),
			value.City,
			value.Pincode);

	private static EmployeeApplicationFamilyInfoSnapshot? Clone(EmployeeApplicationFamilyInfoSnapshot? value) =>
		value == null
			? null
			: new EmployeeApplicationFamilyInfoSnapshot(
				Clone(value.FatherDetails),
				Clone(value.MotherDetails),
				Clone(value.SpouseDetails));

	private static EmployeeApplicationFamilyMemberSnapshot? Clone(EmployeeApplicationFamilyMemberSnapshot? value) =>
		value == null
			? null
			: new EmployeeApplicationFamilyMemberSnapshot(
				value.Name,
				value.Occupation,
				value.MobileNo,
				value.Address1,
				value.Address2,
				value.Address3,
				Clone(value.Country),
				Clone(value.State),
				value.City,
				value.Pincode);

	private static EmployeeApplicationAdditionalInfoSnapshot? Clone(EmployeeApplicationAdditionalInfoSnapshot? value) =>
		value == null
			? null
			: new EmployeeApplicationAdditionalInfoSnapshot(
				value.PersonWithDisability,
				value.SecondLanguage,
				value.IsLibraryMember,
				value.IsTransportMember);

	private static EmployeeApplicationLocationSnapshot? Clone(EmployeeApplicationLocationSnapshot? value) =>
		value == null ? null : new EmployeeApplicationLocationSnapshot(value.Name, value.IsoCode);

	private static Country? MapToCountry(EmployeeApplicationLocationSnapshot? value) =>
		value == null || string.IsNullOrWhiteSpace(value.Name)
			? null
			: new Country(value.Name, value.IsoCode);

	private static State? MapToState(EmployeeApplicationLocationSnapshot? value) =>
		value == null || string.IsNullOrWhiteSpace(value.Name)
			? null
			: new State(value.Name, value.IsoCode);
}
