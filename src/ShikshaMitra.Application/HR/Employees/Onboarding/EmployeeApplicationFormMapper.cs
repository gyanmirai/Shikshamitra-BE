using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using ShikshaMitra.Common;
using Volo.Abp.Validation;

namespace ShikshaMitra.HR.Employees.Onboarding;

internal static class EmployeeApplicationFormMapper
{
	public static EmployeeApplicationLocationInfo? ToLocation(Country? value) =>
		value == null ? null : new EmployeeApplicationLocationInfo { Name = value.Name, IsoCode = value.IsoCode };

	public static EmployeeApplicationLocationInfo? ToLocation(State? value) =>
		value == null ? null : new EmployeeApplicationLocationInfo { Name = value.Name, IsoCode = value.IsoCode };

	private static EmployeeApplicationLocationInfo? ToLocation(EmployeeApplicationLocationSnapshot? value) =>
		value == null ? null : new EmployeeApplicationLocationInfo { Name = value.Name, IsoCode = value.IsoCode };

	public static EmployeeApplicationPersonalInfoDto? ToPersonalInfoDto(
		EmployeeApplicationPersonalInfoSnapshot? value) =>
		value == null
			? null
			: new EmployeeApplicationPersonalInfoDto
			{
				FirstName = value.FirstName,
				MiddleName = value.MiddleName,
				ShortName = value.ShortName,
				LastName = value.LastName,
				Email = value.Email,
				MobileNo = value.MobileNo,
				SecondaryMobileNo = value.SecondaryMobileNo,
				DateOfBirth = value.DateOfBirth?.ToDateTime(TimeOnly.MinValue),
				Gender = value.Gender,
				Religion = value.Religion,
				CasteType = value.CasteType,
				FamilyCaste = value.FamilyCaste,
				MaritalStatus = value.MaritalStatus,
				BloodGroup = value.BloodGroup,
				IsTeaching = value.IsTeaching,
				Department = value.Department,
				Designation = value.Designation,
				Qualification = value.Qualification,
				IdentificationMark1 = value.IdentificationMark1,
				Address1 = value.Address1,
				Address2 = value.Address2,
				Address3 = value.Address3,
				Country = ToLocation(value.Country),
				State = ToLocation(value.State),
				City = value.City,
				Pincode = value.Pincode
			};

	public static EmployeeApplicationFamilyInfoDto? ToFamilyInfoDto(
		EmployeeApplicationFamilyInfoSnapshot? value) =>
		value == null
			? null
			: new EmployeeApplicationFamilyInfoDto
			{
				FatherDetails = ToFamilyMemberDto(value.FatherDetails),
				MotherDetails = ToFamilyMemberDto(value.MotherDetails),
				SpouseDetails = ToFamilyMemberDto(value.SpouseDetails)
			};

	public static EmployeeApplicationAdditionalInfoDto? ToAdditionalInfoDto(
		EmployeeApplicationAdditionalInfoSnapshot? value) =>
		value == null
			? null
			: new EmployeeApplicationAdditionalInfoDto
			{
				PersonWithDisability = value.PersonWithDisability,
				SecondLanguage = value.SecondLanguage,
				IsLibraryMember = value.IsLibraryMember,
				IsTransportMember = value.IsTransportMember
			};

	public static EmployeeApplicationWorkExperienceDto ToWorkExperienceDto(WorkExperience experience)
	{
		var (city, state, country) = experience.OrganizationAddress == null
			? (experience.City, ToLocation(experience.StateName, experience.StateIsoCode), ToLocation(experience.CountryName, experience.CountryIsoCode))
			: ParseWorkExperienceAddress(experience.OrganizationAddress);
		return new EmployeeApplicationWorkExperienceDto
		{
			MediumStageName = experience.OrganizationName,
			Designation = experience.Designation,
			Department = experience.Department,
			City = city,
			State = state,
			Country = country,
			StartDate = experience.FromDate?.ToDateTime(TimeOnly.MinValue),
			EndDate = experience.ToDate?.ToDateTime(TimeOnly.MinValue)
		};
	}

	private static EmployeeApplicationLocationInfo? ToLocation(string? name, string? isoCode) =>
		string.IsNullOrWhiteSpace(name) ? null : new() { Name = name, IsoCode = isoCode ?? string.Empty };

	public static void ValidateWorkExperiences(IReadOnlyList<EmployeeApplicationWorkExperienceDto> input, DateTime now)
	{
		var errors = new List<ValidationResult>();
		PublicEmployeeApplicationSubmitValidation.ValidateWorkExperiences(input,
			PublicEmployeeApplicationSubmitValidation.GetInstitutionDate(now), errors);
		if (errors.Count > 0)
		{
			throw new AbpValidationException("Work experience validation failed.", errors);
		}
	}

	public static WorkExperience ToWorkExperience(EmployeeApplicationWorkExperienceDto input) =>
		new(
			input.MediumStageName,
			null,
			input.StartDate.HasValue ? DateOnly.FromDateTime(input.StartDate.Value) : null,
			input.EndDate.HasValue ? DateOnly.FromDateTime(input.EndDate.Value) : null,
			input.Department,
			input.Designation,
			null,
			null,
			input.City,
			input.State?.Name,
			input.State?.IsoCode,
			input.Country?.Name,
			input.Country?.IsoCode);

	private static EmployeeApplicationFamilyMemberDto? ToFamilyMemberDto(
		EmployeeApplicationFamilyMemberSnapshot? value) =>
		value == null
			? null
			: new EmployeeApplicationFamilyMemberDto
			{
				Name = value.Name,
				Occupation = value.Occupation,
				MobileNo = value.MobileNo,
				Address1 = value.Address1,
				Address2 = value.Address2,
				Address3 = value.Address3,
				Country = ToLocation(value.Country),
				State = ToLocation(value.State),
				City = value.City,
				Pincode = value.Pincode
			};

	private static (string? City, EmployeeApplicationLocationInfo? State, EmployeeApplicationLocationInfo? Country)
		ParseWorkExperienceAddress(string? address)
	{
		if (string.IsNullOrWhiteSpace(address))
		{
			return (null, null, null);
		}
		var parts = address.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		return (
			parts.Length > 0 ? parts[0] : null,
			parts.Length > 1 ? ParseLocationPart(parts[1]) : null,
			parts.Length > 2 ? ParseLocationPart(parts[2]) : null);
	}

	private static EmployeeApplicationLocationInfo? ParseLocationPart(string? part)
	{
		if (string.IsNullOrWhiteSpace(part))
		{
			return null;
		}
		var openParen = part.LastIndexOf('(');
		var closeParen = part.LastIndexOf(')');
		return openParen > 0 && closeParen > openParen
			? new EmployeeApplicationLocationInfo
			{
				Name = part[..openParen].Trim(),
				IsoCode = part[(openParen + 1)..closeParen].Trim()
			}
			: new EmployeeApplicationLocationInfo
			{
				Name = part.Trim(),
				IsoCode = string.Empty
			};
	}

	internal static void ApplyWorkAssignment(EmployeeApplication application, EmployeeWorkAssignmentSummaryDto assignment) =>
		application.SetWorkAssignment(assignment.Mode, assignment.AcademicYearId, assignment.AcademicYearName,
			assignment.OrganizationIds, assignment.OrganizationLabels);
}
