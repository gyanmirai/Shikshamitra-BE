using System;
using System.Linq;
using ShikshaMitra.HR.Employees.Onboarding;

namespace ShikshaMitra.HR.Employees.WorkExperienceContracts;

public static class EmployeeWorkExperienceProjection
{
	public static WorkExperienceContract ToContract(WorkExperience experience)
	{
		var (countryName, countryIsoCode, stateName, stateIsoCode, city) = experience.OrganizationAddress == null
			? (experience.CountryName, experience.CountryIsoCode, experience.StateName, experience.StateIsoCode, experience.City)
			: ParseAddress(experience.OrganizationAddress);

		return new WorkExperienceContract
		{
			Id = null,
			MediumStageName = experience.OrganizationName,
			Designation = experience.Designation,
			Department = experience.Department,
			City = city,
			Country = !string.IsNullOrEmpty(countryName)
				? new CountryInfo { Name = countryName, IsoCode = countryIsoCode ?? string.Empty }
				: null,
			State = !string.IsNullOrEmpty(stateName)
				? new StateInfo { Name = stateName, IsoCode = stateIsoCode ?? string.Empty }
				: null,
			StartDate = experience.FromDate?.ToDateTime(TimeOnly.MinValue),
			EndDate = experience.ToDate?.ToDateTime(TimeOnly.MinValue)
		};
	}

	internal static EmployeeApplicationWorkExperienceDto ToApplicationRow(WorkExperienceContract? row) =>
		row == null ? new() : new()
		{
			MediumStageName = row.MediumStageName,
			Designation = row.Designation,
			Department = row.Department,
			City = row.City,
			State = row.State == null ? null : new() { Name = row.State.Name, IsoCode = row.State.IsoCode },
			Country = row.Country == null ? null : new() { Name = row.Country.Name, IsoCode = row.Country.IsoCode },
			StartDate = row.StartDate,
			EndDate = row.EndDate
		};

	private static (string? countryName, string? countryIsoCode, string? stateName, string? stateIsoCode, string? city)
		ParseAddress(string? address)
	{
		if (string.IsNullOrEmpty(address))
		{
			return (null, null, null, null, null);
		}

		var parts = address.Split(',').Select(p => p.Trim()).ToArray();

		string? city = null;
		string? stateName = null;
		string? stateIsoCode = null;
		string? countryName = null;
		string? countryIsoCode = null;

		foreach (var part in parts)
		{
			var parsed = ParseAddressPart(part);
			if (parsed.isoCode != null)
			{
				if (countryName == null)
				{
					countryName = parsed.name;
					countryIsoCode = parsed.isoCode;
				}
				else if (stateName == null)
				{
					stateName = countryName;
					stateIsoCode = countryIsoCode;
					countryName = parsed.name;
					countryIsoCode = parsed.isoCode;
				}
			}
			else if (city == null)
			{
				city = parsed.name;
			}
		}

		return (countryName, countryIsoCode, stateName, stateIsoCode, city);
	}

	private static (string? name, string? isoCode) ParseAddressPart(string part)
	{
		var openParen = part.IndexOf('(');
		var closeParen = part.IndexOf(')');

		if (openParen > 0 && closeParen > openParen)
		{
			var name = part[..openParen].Trim();
			var isoCode = part[(openParen + 1)..closeParen].Trim();
			return (name, isoCode);
		}

		return (part.Trim(), null);
	}
}
