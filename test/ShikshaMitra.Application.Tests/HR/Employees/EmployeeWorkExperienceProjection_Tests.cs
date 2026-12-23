using ShikshaMitra.HR.Employees.WorkExperienceContracts;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Employees;

public class EmployeeWorkExperienceProjection_Tests
{
	[Theory]
	[InlineData("West, Surat, Gujarat (GJ), India (IN)", "West, Surat", "GJ", "IN")]
	[InlineData("Ward (North), Surat", "Ward (North), Surat", null, null)]
	[InlineData("Surat, India (IN)", "Surat", null, "IN")]
	[InlineData("Surat (old), Gujarat (GJ), India (IN)", "Surat (old)", "GJ", "IN")]
	public void Reads_coded_suffixes_without_dropping_legacy_city_text(
		string address, string city, string? state, string? country)
	{
		var row = new WorkExperience("School", address, null, null, null, "Teacher", null, null);
		var result = EmployeeWorkExperienceProjection.ToContract(row);
		result.City.ShouldBe(city);
		result.State?.IsoCode.ShouldBe(state);
		result.Country?.IsoCode.ShouldBe(country);
	}
}
