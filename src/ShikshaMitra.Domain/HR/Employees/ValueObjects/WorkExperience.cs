using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Values;

namespace ShikshaMitra.HR.Employees;

public class WorkExperience : ValueObject
{
	public string? OrganizationName { get; private set; }
	public string? OrganizationAddress { get; private set; }
	public string? City { get; private set; }
	public string? StateName { get; private set; }
	public string? StateIsoCode { get; private set; }
	public string? CountryName { get; private set; }
	public string? CountryIsoCode { get; private set; }
	public DateOnly? FromDate { get; private set; }
	public DateOnly? ToDate { get; private set; }
	public string? Department { get; private set; }
	public string? Designation { get; private set; }
	public string? Responsibilities { get; private set; }
	public string? References { get; private set; }

	private WorkExperience() { }

	public WorkExperience(
		string? organizationName,
		string? organizationAddress,
		DateOnly? fromDate,
		DateOnly? toDate,
		string? department,
		string? designation,
		string? responsibilities,
		string? references,
		string? city = null,
		string? stateName = null,
		string? stateIsoCode = null,
		string? countryName = null,
		string? countryIsoCode = null)
	{
		OrganizationName = organizationName;
		OrganizationAddress = organizationAddress;
		City = city;
		StateName = stateName;
		StateIsoCode = stateIsoCode;
		CountryName = countryName;
		CountryIsoCode = countryIsoCode;
		FromDate = fromDate;
		ToDate = toDate;
		Department = department;
		Designation = designation;
		Responsibilities = responsibilities;
		References = references;
	}

	internal static void ValidateDateRanges(IEnumerable<WorkExperience> workExperiences)
	{
		if (workExperiences.Any(experience => experience.FromDate.HasValue && experience.ToDate.HasValue &&
			experience.ToDate.Value < experience.FromDate.Value))
		{
			throw new BusinessException(HRErrorCodes.WorkExperienceEndDateBeforeStartDate);
		}
	}

	protected override IEnumerable<object> GetAtomicValues()
	{
		yield return OrganizationName ?? string.Empty;
		yield return OrganizationAddress ?? string.Empty;
		yield return City ?? string.Empty;
		yield return StateName ?? string.Empty;
		yield return StateIsoCode ?? string.Empty;
		yield return CountryName ?? string.Empty;
		yield return CountryIsoCode ?? string.Empty;
		yield return FromDate?.ToString() ?? string.Empty;
		yield return ToDate?.ToString() ?? string.Empty;
		yield return Department ?? string.Empty;
		yield return Designation ?? string.Empty;
		yield return Responsibilities ?? string.Empty;
		yield return References ?? string.Empty;
	}
}
