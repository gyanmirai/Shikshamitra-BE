using System;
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
			OriginalAddress = experience.OrganizationAddress,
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

		// The former writer appended coded state and country after a free-text city.
		// Read only that suffix. Earlier commas and parenthetical text belong to the city.
		var remaining = address.Trim();
		var country = TakeCodedSuffix(ref remaining);
		var state = country == null ? null : TakeCodedSuffix(ref remaining);
		return (country?.Name, country?.Code, state?.Name, state?.Code,
			remaining.Length == 0 ? null : remaining);
	}

	private static (string Name, string Code)? TakeCodedSuffix(ref string address)
	{
		var start = address.LastIndexOf(',') + 1;
		var part = address[start..].Trim();
		var open = part.LastIndexOf('(');
		if (open <= 0 || !part.EndsWith(')')) return null;
		var code = part[(open + 1)..^1].Trim();
		if (code.Length is < 1 or > 3 || code.AsSpan().ContainsAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789")) return null;
		var name = part[..open].Trim();
		if (name.Length == 0) return null;
		address = start == 0 ? string.Empty : address[..(start - 1)].Trim();
		return (name, code);
	}
}
