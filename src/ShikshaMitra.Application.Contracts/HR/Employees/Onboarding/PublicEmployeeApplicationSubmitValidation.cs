using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.RegularExpressions;

namespace ShikshaMitra.HR.Employees.Onboarding;

public static partial class PublicEmployeeApplicationSubmitValidation
{
	private const int StateIsoCodeMaxLength = 3;
	private const int CountryIsoCodeMaxLength = 3;
	private static readonly Regex IndianMobileRegex = new(@"^[6-9]\d{9}$", RegexOptions.Compiled);
	private static readonly Regex PincodeRegex = new(@"^\d{6}$", RegexOptions.Compiled);

	public static IReadOnlyList<ValidationResult> Validate(
		PublicEmployeeApplicationSubmitDto? input,
		DateOnly currentDate)
	{
		var results = new List<ValidationResult>();
		if (input == null)
		{
			Add(results, "Application data is required.", "data");
			return results;
		}

		ValidatePersonalInfo(input.PersonalInfo, currentDate, results);
		ValidateProfileDetails(input.FamilyInfo, input.AdditionalInfo, results);
		ValidateWorkExperiences(input.WorkExperiences, currentDate, results);

		return results;
	}

	public static void ValidateProfileDetails(
		EmployeeApplicationFamilyInfoDto? familyInfo,
		EmployeeApplicationAdditionalInfoDto? additionalInfo,
		List<ValidationResult> results)
	{
		ValidateFamilyInfo(familyInfo, results);
		ValidateAdditionalInfo(additionalInfo, results);
	}

	private static void RequiredEnum(
		List<ValidationResult> results,
		int? value,
		int min,
		int max,
		string path,
		string requiredMessage)
	{
		if (!value.HasValue)
		{
			Add(results, requiredMessage, path);
			return;
		}

		OptionalEnum(results, value, min, max, path, path);
	}

	private static void OptionalEnum(
		List<ValidationResult> results,
		int? value,
		int min,
		int max,
		string path,
		string label)
	{
		if (value.HasValue && (value.Value < min || value.Value > max))
		{
			Add(results, $"{label} has an invalid value.", path);
		}
	}

	private static void Required(
		List<ValidationResult> results,
		string? value,
		string path,
		string message)
	{
		if (IsBlank(value))
		{
			Add(results, message, path);
		}
	}

	private static void Max(
		List<ValidationResult> results,
		string? value,
		int maxLength,
		string path,
		string label)
	{
		if (value != null && value.Trim().Length > maxLength)
		{
			Add(results, $"{label} must be {maxLength} characters or less.", path);
		}
	}

	private static bool IsEmptyLocation(EmployeeApplicationLocationInfo? location) =>
		location == null || (IsBlank(location.Name) && IsBlank(location.IsoCode));

	private static string NormalizeDigits(string? value) =>
		value == null ? string.Empty : new string(value.Where(char.IsDigit).ToArray());

	public static DateOnly GetInstitutionDate(DateTime value) =>
		EmployeeApplicationInstitutionClock.GetDate(value);

	private static int CalculateAge(DateOnly dateOfBirth, DateOnly referenceDate)
	{
		var age = referenceDate.Year - dateOfBirth.Year;
		if (referenceDate < dateOfBirth.AddYears(age))
		{
			age--;
		}

		return age;
	}

	private static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);

	private static void Add(List<ValidationResult> results, string message, string memberName) =>
		results.Add(new ValidationResult(message, [memberName]));
}
