using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.RegularExpressions;

namespace ShikshaMitra.HR.Employees.Onboarding;

public static partial class PublicEmployeeApplicationSubmitValidation
{
	private static void ValidateFamilyInfo(
		EmployeeApplicationFamilyInfoDto? familyInfo,
		List<ValidationResult> results)
	{
		if (familyInfo == null)
		{
			return;
		}

		ValidateFamilyMember(familyInfo.FatherDetails, "familyInfo.fatherDetails", "Father", results);
		ValidateFamilyMember(familyInfo.MotherDetails, "familyInfo.motherDetails", "Mother", results);
		ValidateFamilyMember(familyInfo.SpouseDetails, "familyInfo.spouseDetails", "Spouse", results);
	}

	private static void ValidateFamilyMember(
		EmployeeApplicationFamilyMemberDto? member,
		string path,
		string label,
		List<ValidationResult> results)
	{
		if (member == null)
		{
			return;
		}

		if (IsEmptyFamilyMember(member))
		{
			Add(results, $"{label} details are empty. Remove the row or enter the name.", $"{path}.name");
			return;
		}

		Required(results, member.Name, $"{path}.name", $"{label} name is required.");
		Max(results, member.Name, 256, $"{path}.name", $"{label} name");
		Max(results, member.Occupation, 256, $"{path}.occupation", $"{label} occupation");
		ValidateIndianMobile(results, member.MobileNo, $"{path}.mobileNo");
		Max(results, member.Address1, 512, $"{path}.address1", $"{label} address line 1");
		Max(results, member.Address2, 512, $"{path}.address2", $"{label} address line 2");
		Max(results, member.Address3, 512, $"{path}.address3", $"{label} address line 3");
		Max(results, member.City, 128, $"{path}.city", $"{label} city");
		ValidatePincode(results, member.Pincode, $"{path}.pincode");
		ValidateLocation(results, member.Country, $"{path}.country", $"{label} country", required: false, CountryIsoCodeMaxLength);
		ValidateLocation(results, member.State, $"{path}.state", $"{label} state", required: false, StateIsoCodeMaxLength);
	}

	private static void ValidateAdditionalInfo(
		EmployeeApplicationAdditionalInfoDto? additionalInfo,
		List<ValidationResult> results)
	{
		if (additionalInfo == null)
		{
			return;
		}

		Max(results, additionalInfo.SecondLanguage, 50, "additionalInfo.secondLanguage", "Second language");
	}

	public static void ValidateWorkExperiences(
		IReadOnlyList<EmployeeApplicationWorkExperienceDto>? workExperiences,
		DateOnly currentDate,
		List<ValidationResult> results)
	{
		if (workExperiences == null)
		{
			Add(results, "Supply work history as a list.", "workExperiences");
			return;
		}

		for (var i = 0; i < workExperiences.Count; i++)
		{
			var workExperience = workExperiences[i];
			var path = $"workExperiences[{i}]";
			if (workExperience == null || IsEmptyWorkExperience(workExperience))
			{
				Add(results, "Remove empty work experience rows or complete organization, designation, and start date.", $"{path}.mediumStageName");
				continue;
			}

			Required(results, workExperience.MediumStageName, $"{path}.mediumStageName", "Organization is required.");
			Max(results, workExperience.MediumStageName, 256, $"{path}.mediumStageName", "Organization");
			Required(results, workExperience.Designation, $"{path}.designation", "Designation is required.");
			Max(results, workExperience.Designation, 256, $"{path}.designation", "Designation");
			Max(results, workExperience.Department, 256, $"{path}.department", "Department");
			Max(results, workExperience.City, 128, $"{path}.city", "City");
			EmployeeApplicationDateRules.ValidateWorkExperience(
				workExperience.StartDate,
				workExperience.EndDate,
				currentDate,
				path,
				results);
			ValidateLocation(results, workExperience.Country, $"{path}.country", "Country", required: false, CountryIsoCodeMaxLength);
			ValidateLocation(results, workExperience.State, $"{path}.state", "State", required: false, StateIsoCodeMaxLength);
		}
	}

	private static bool IsEmptyWorkExperience(EmployeeApplicationWorkExperienceDto input) =>
		IsBlank(input.MediumStageName) &&
		IsBlank(input.Designation) &&
		IsBlank(input.Department) &&
		IsBlank(input.City) &&
		input.StartDate == null &&
		input.EndDate == null &&
		IsEmptyLocation(input.Country) &&
		IsEmptyLocation(input.State);

	private static bool IsEmptyFamilyMember(EmployeeApplicationFamilyMemberDto input) =>
		IsBlank(input.Name) &&
		IsBlank(input.Occupation) &&
		IsBlank(input.MobileNo) &&
		IsBlank(input.Address1) &&
		IsBlank(input.Address2) &&
		IsBlank(input.Address3) &&
		IsBlank(input.City) &&
		IsBlank(input.Pincode) &&
		IsEmptyLocation(input.Country) &&
		IsEmptyLocation(input.State);
}
