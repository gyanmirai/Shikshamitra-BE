using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.RegularExpressions;

namespace ShikshaMitra.HR.Employees.Onboarding;

public static partial class PublicEmployeeApplicationSubmitValidation
{
	private static void ValidatePersonalInfo(
		EmployeeApplicationPersonalInfoDto? personalInfo,
		DateOnly currentDate,
		List<ValidationResult> results)
	{
		if (personalInfo == null)
		{
			Add(results, "Personal information is required.", "personalInfo");
			return;
		}

		Required(results, personalInfo.FirstName, "personalInfo.firstName", "First name is required.");
		Max(results, personalInfo.FirstName, 256, "personalInfo.firstName", "First name");
		Max(results, personalInfo.MiddleName, 256, "personalInfo.middleName", "Middle name");
		Max(results, personalInfo.ShortName, 128, "personalInfo.shortName", "Short name");
		Required(results, personalInfo.LastName, "personalInfo.lastName", "Last name is required.");
		Max(results, personalInfo.LastName, 256, "personalInfo.lastName", "Last name");

		Required(results, personalInfo.Email, "personalInfo.email", "Email is required.");
		Max(results, personalInfo.Email, 256, "personalInfo.email", "Email");
		if (!string.IsNullOrWhiteSpace(personalInfo.Email) &&
		    !new EmailAddressAttribute().IsValid(personalInfo.Email))
		{
			Add(results, "Enter a valid email address.", "personalInfo.email");
		}

		Required(results, personalInfo.MobileNo, "personalInfo.mobileNo", "Mobile number is required.");
		ValidateIndianMobile(results, personalInfo.MobileNo, "personalInfo.mobileNo", required: true);
		ValidateIndianMobile(results, personalInfo.SecondaryMobileNo, "personalInfo.secondaryMobileNo");
		if (!string.IsNullOrWhiteSpace(personalInfo.SecondaryMobileNo) &&
		    NormalizeDigits(personalInfo.MobileNo) == NormalizeDigits(personalInfo.SecondaryMobileNo))
		{
			Add(results, "Secondary mobile number must be different from the primary mobile number.", "personalInfo.secondaryMobileNo");
		}

		if (!personalInfo.DateOfBirth.HasValue)
		{
			Add(results, "Date of birth is required.", "personalInfo.dateOfBirth");
		}
		else
		{
			var dob = DateOnly.FromDateTime(personalInfo.DateOfBirth.Value);
			if (dob >= currentDate)
			{
				Add(results, "Date of birth must be in the past.", "personalInfo.dateOfBirth");
			}
			else if (CalculateAge(dob, currentDate) < 18)
			{
				Add(results, "Applicant must be at least 18 years old.", "personalInfo.dateOfBirth");
			}
		}

		RequiredEnum(results, personalInfo.Gender, 1, 2, "personalInfo.gender", "Gender is required.");
		RequiredEnum(results, personalInfo.CasteType, 0, 3, "personalInfo.casteType", "Category is required.");
		RequiredEnum(results, personalInfo.MaritalStatus, 0, 3, "personalInfo.maritalStatus", "Marital status is required.");
		OptionalEnum(results, personalInfo.BloodGroup, 1, 8, "personalInfo.bloodGroup", "Blood group");
		Required(results, personalInfo.Religion, "personalInfo.religion", "Religion is required.");
		Max(results, personalInfo.Religion, 128, "personalInfo.religion", "Religion");
		Required(results, personalInfo.FamilyCaste, "personalInfo.familyCaste", "Family caste is required.");
		Max(results, personalInfo.FamilyCaste, 128, "personalInfo.familyCaste", "Family caste");
		Max(results, personalInfo.Department, 256, "personalInfo.department", "Department");
		Max(results, personalInfo.Designation, 256, "personalInfo.designation", "Designation");
		Max(results, personalInfo.Qualification, 512, "personalInfo.qualification", "Qualification");
		Max(results, personalInfo.IdentificationMark1, 256, "personalInfo.identificationMark1", "Identification mark");

		Required(results, personalInfo.Address1, "personalInfo.address1", "Address line 1 is required.");
		Required(results, personalInfo.Address2, "personalInfo.address2", "Address line 2 is required.");
		Max(results, personalInfo.Address1, 512, "personalInfo.address1", "Address line 1");
		Max(results, personalInfo.Address2, 512, "personalInfo.address2", "Address line 2");
		Max(results, personalInfo.Address3, 512, "personalInfo.address3", "Address line 3");
		ValidateLocation(results, personalInfo.Country, "personalInfo.country", "Country", required: true, CountryIsoCodeMaxLength);
		ValidateLocation(results, personalInfo.State, "personalInfo.state", "State", required: true, StateIsoCodeMaxLength);
		Required(results, personalInfo.City, "personalInfo.city", "City is required.");
		Max(results, personalInfo.City, 128, "personalInfo.city", "City");
		ValidatePincode(results, personalInfo.Pincode, "personalInfo.pincode");
	}

	private static void ValidateLocation(
		List<ValidationResult> results,
		EmployeeApplicationLocationInfo? location,
		string path,
		string label,
		bool required,
		int isoCodeMaxLength)
	{
		if (location == null)
		{
			if (required)
			{
				Add(results, $"{label} is required.", path);
			}

			return;
		}

		if (required || !IsBlank(location.Name) || !IsBlank(location.IsoCode))
		{
			Required(results, location.Name, $"{path}.name", $"{label} name is required.");
			Required(results, location.IsoCode, $"{path}.isoCode", $"{label} ISO code is required.");
		}

		Max(results, location.Name, 128, $"{path}.name", $"{label} name");
		Max(results, location.IsoCode, isoCodeMaxLength, $"{path}.isoCode", $"{label} ISO code");
	}

	private static void ValidateIndianMobile(
		List<ValidationResult> results,
		string? value,
		string path,
		bool required = false)
	{
		if (IsBlank(value))
		{
			if (required)
			{
				Add(results, "Mobile number is required.", path);
			}

			return;
		}

		if (!IndianMobileRegex.IsMatch(value!.Trim()))
		{
			Add(results, "Mobile number must be 10 digits starting with 6-9.", path);
		}
	}

	private static void ValidatePincode(List<ValidationResult> results, string? value, string path)
	{
		Max(results, value, 10, path, "Pincode");
		if (!IsBlank(value) && !PincodeRegex.IsMatch(value!.Trim()))
		{
			Add(results, "Pincode must be 6 digits.", path);
		}
	}
}
