using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.WorkExperienceContracts;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Employees;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class WorkExperienceApi_Tests : ShikshaMitraApiTestBase
{
	private const string BaseUrl = "/api/employees";

	public WorkExperienceApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	#region Tier 0 — Critical

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Work_Experience()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WExpGet");

		var response = await Client.GetAsync($"{BaseUrl}/{empId}/work-experience");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Update_Work_Experience()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WExpPut");

		var start = new DateTime(2023, 4, 14, 12, 0, 0, DateTimeKind.Utc);
		var end = new DateTime(2025, 4, 14, 12, 0, 0, DateTimeKind.Utc);

		var request = new List<WorkExperienceContract>
		{
			new()
			{
				MediumStageName = "Previous School",
				Designation = "Assistant Teacher",
				Department = "Mathematics",
				StartDate = start,
				EndDate = end,
				City = "Mumbai",
			}
		};

		var response = await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/work-experience", request, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var body = await GetAndReadAsync<List<WorkExperienceContract>>($"{BaseUrl}/{empId}/work-experience");
		body.Count.ShouldBe(1);
		body[0].MediumStageName.ShouldBe("Previous School");
		body[0].Designation.ShouldBe("Assistant Teacher");
		body[0].Department.ShouldBe("Mathematics");
		body[0].City.ShouldBe("Mumbai");
		DateOnly.FromDateTime(body[0].StartDate!.Value).ShouldBe(DateOnly.FromDateTime(start));
		DateOnly.FromDateTime(body[0].EndDate!.Value).ShouldBe(DateOnly.FromDateTime(end));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Reversed_Work_Experience_Without_Replacing_History()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WExpChronology");
		var path = $"{BaseUrl}/{empId}/work-experience";
		var original = new List<WorkExperienceContract>
		{
			new() { MediumStageName = "One-day engagement", Designation = "Teacher", StartDate = new DateTime(2024, 6, 1), EndDate = new DateTime(2024, 6, 1) },
			new() { MediumStageName = "Ongoing engagement", Designation = "Teacher", StartDate = new DateTime(2025, 6, 1) }
		};
		(await Client.PutCurrentProfileAsync(path, original, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);

		var invalid = new List<WorkExperienceContract>
		{
			new() { MediumStageName = "Changed valid row", Designation = "Teacher", StartDate = new DateTime(2024, 6, 1) },
			new() { MediumStageName = "Reversed date range", Designation = "Teacher", StartDate = new DateTime(2025, 6, 1), EndDate = new DateTime(2025, 5, 31) }
		};
		using var response = await Client.PutCurrentProfileAsync(path, invalid, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await response.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.WorkExperienceEndDateBeforeStartDate);

		var saved = await GetAndReadAsync<List<WorkExperienceContract>>(path);
		saved.Count.ShouldBe(2);
		var sameDay = saved.Single(row => row.MediumStageName == "One-day engagement");
		DateOnly.FromDateTime(sameDay.StartDate!.Value).ShouldBe(new DateOnly(2024, 6, 1));
		DateOnly.FromDateTime(sameDay.EndDate!.Value).ShouldBe(new DateOnly(2024, 6, 1));
		saved.Single(row => row.MediumStageName == "Ongoing engagement").EndDate.ShouldBeNull();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Preserve_Sparse_Locations_And_Punctuation()
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WExpSparse");
		var path = $"{BaseUrl}/{id}/work-experience";
		WorkExperienceContract[] rows =
		[
			new()
			{
				MediumStageName = "First", Designation = "Teacher", StartDate = new DateTime(2020, 1, 1),
				City = "Sector 1, Pune (East)", State = new() { Name = "Maharashtra", IsoCode = "MH" }
			},
			new()
			{
				MediumStageName = "Second", Designation = "Teacher", StartDate = new DateTime(2021, 1, 1),
				Country = new() { Name = "Korea, Republic of", IsoCode = "KR" }
			}
		];
		(await Client.PutCurrentProfileAsync(path, rows, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);
		var saved = await GetAndReadAsync<List<WorkExperienceContract>>(path);
		saved.Count.ShouldBe(2);
		saved[0].City.ShouldBe("Sector 1, Pune (East)");
		saved[0].State!.Name.ShouldBe("Maharashtra");
		saved[0].State!.IsoCode.ShouldBe("MH");
		saved[0].Country.ShouldBeNull();
		saved[1].City.ShouldBeNull();
		saved[1].State.ShouldBeNull();
		saved[1].Country!.Name.ShouldBe("Korea, Republic of");
		saved[1].Country!.IsoCode.ShouldBe("KR");
	}

	[Theory]
	[InlineData("null")]
	[InlineData("{}")]
	[InlineData("""{"mediumStageName":" ","designation":"Teacher","startDate":"2024-01-01"}""")]
	[InlineData("""{"mediumStageName":"School","designation":" ","startDate":"2024-01-01"}""")]
	[InlineData("""{"mediumStageName":"School","designation":"Teacher","endDate":"2024-01-01"}""")]
	[InlineData("""{"mediumStageName":"School","designation":"Teacher","startDate":"9999-01-01"}""")]
	[InlineData("""{"mediumStageName":"School","designation":"Teacher","startDate":"2024-01-01","endDate":"9999-01-01"}""")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Invalid_Row_Cannot_Replace_Work_History(string invalidRow)
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WExpInvalid");
		var path = $"{BaseUrl}/{id}/work-experience";
		var original = new WorkExperienceContract { MediumStageName = "Saved", Designation = "Teacher", StartDate = new DateTime(2020, 1, 1) };
		(await Client.PutCurrentProfileAsync(path, new[] { original }, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);
		var json = $$"""[{"mediumStageName":"Changed","designation":"Teacher","startDate":"2020-01-01"},{{invalidRow}}]""";
		using var response = await Client.PutCurrentProfileAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var saved = await GetAndReadAsync<List<WorkExperienceContract>>(path);
		saved.Single().MediumStageName.ShouldBe("Saved");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Forbid_Non_Hr_User_From_Updating_Work_Experience()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WExpAuth");
		using var nonHrClient = Factory.CreateClient();
		nonHrClient.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		nonHrClient.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");

		var response = await nonHrClient.PutCurrentProfileAsync(
			$"{BaseUrl}/{empId}/work-experience",
			new List<WorkExperienceContract>
			{
				new()
				{
					MediumStageName = "Previous School",
					Designation = "Assistant Teacher",
					StartDate = new DateTime(2023, 4, 14, 12, 0, 0, DateTimeKind.Utc),
				}
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Theory]
	[InlineData("2008-06-01", "2015-04-30")]
	[InlineData("2008-06-01T00:00:00+05:30", "2015-04-30T00:00:00+05:30")]
	[InlineData("2008-06-01T23:30:00-07:00", "2015-04-30T23:30:00-07:00")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Persist_Work_Experience_When_Json_Uses_CamelCase_And_Offset_Dates(string start, string end)
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WExpStgJson");

		var json =
			$$"""
			[{"mediumStageName":"La Net Solution","designation":"Software engineer trainee","department":"Frontend","country":{"name":"India","isoCode":"IN"},"state":{"name":"Gujarat","isoCode":"GJ"},"city":"Surat","startDate":"{{start}}","endDate":"{{end}}"}]
			""";

		var putResponse = await Client.PutCurrentProfileAsync(
			$"{BaseUrl}/{empId}/work-experience",
			new StringContent(json.Trim(), Encoding.UTF8, "application/json"));
		putResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var body = await GetAndReadAsync<List<WorkExperienceContract>>($"{BaseUrl}/{empId}/work-experience");
		body.Count.ShouldBe(1);
		body[0].MediumStageName.ShouldBe("La Net Solution");
		body[0].Designation.ShouldBe("Software engineer trainee");
		body[0].Department.ShouldBe("Frontend");
		body[0].City.ShouldBe("Surat");
		body[0].Country.ShouldNotBeNull();
		body[0].Country!.IsoCode.ShouldBe("IN");
		body[0].State.ShouldNotBeNull();
		body[0].State!.IsoCode.ShouldBe("GJ");
		body[0].StartDate.ShouldBe(new DateTime(2008, 6, 1));
		body[0].EndDate.ShouldBe(new DateTime(2015, 4, 30));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Return_Data_On_Get_Immediately_After_Put()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WExpImmediate");

		var request = new List<WorkExperienceContract>
		{
			new()
			{
				MediumStageName = "Immediate Co",
				Designation = "Engineer",
				StartDate = new DateTime(2025, 6, 1, 12, 0, 0, DateTimeKind.Utc),
			}
		};

		var put = await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/work-experience", request, JsonOptions);
		put.StatusCode.ShouldBe(HttpStatusCode.OK);

		var get = await Client.GetAsync($"{BaseUrl}/{empId}/work-experience");
		get.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await get.Content.ReadFromJsonAsync<List<WorkExperienceContract>>(JsonOptions);
		body.ShouldNotBeNull();
		body!.Count.ShouldBe(1);
		body[0].MediumStageName.ShouldBe("Immediate Co");
	}

	#endregion

	#region Tier 1 — Important

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Error_For_Nonexistent_Employee()
	{
		var response = await Client.GetAsync($"{BaseUrl}/{Guid.NewGuid()}/work-experience");

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	#endregion

	#region Tier 2 — Extended

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Update_Multiple_Experiences()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WExpMulti");

		var request = new List<WorkExperienceContract>
		{
			new()
			{
				MediumStageName = "School A",
				Designation = "Teacher",
				Department = "Science",
				StartDate = DateTime.UtcNow.AddYears(-5),
				EndDate = DateTime.UtcNow.AddYears(-3),
			},
			new()
			{
				MediumStageName = "School B",
				Designation = "Senior Teacher",
				Department = "Physics",
				StartDate = DateTime.UtcNow.AddYears(-3),
				EndDate = DateTime.UtcNow.AddMonths(-6),
			}
		};

		var response = await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/work-experience", request, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/work-experience");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await getResponse.Content.ReadFromJsonAsync<List<WorkExperienceContract>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Count.ShouldBeGreaterThanOrEqualTo(2);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Clear_Experiences_With_Empty_List()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WExpClear");

		var populateRequest = new List<WorkExperienceContract>
		{
			new()
			{
				MediumStageName = "School To Clear",
				Designation = "Teacher",
				Department = "English",
				StartDate = DateTime.UtcNow.AddYears(-2),
				EndDate = DateTime.UtcNow.AddMonths(-1),
			}
		};
		await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/work-experience", populateRequest, JsonOptions);

		var clearResponse = await Client.PutCurrentProfileAsync(
			$"{BaseUrl}/{empId}/work-experience",
			new List<WorkExperienceContract>(),
			JsonOptions);
		clearResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/work-experience");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await getResponse.Content.ReadFromJsonAsync<List<WorkExperienceContract>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Count.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Update_With_Country_State_Info()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WExpGeo");

		var request = new List<WorkExperienceContract>
		{
			new()
			{
				MediumStageName = "International School",
				Designation = "Principal",
				Department = "Administration",
				Country = new WorkExperienceContracts.CountryInfo { Name = "India", IsoCode = "IN" },
				State = new WorkExperienceContracts.StateInfo { Name = "Maharashtra", IsoCode = "MH" },
				City = "Pune",
				StartDate = DateTime.UtcNow.AddYears(-4),
				EndDate = DateTime.UtcNow.AddYears(-1),
			}
		};

		var response = await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/work-experience", request, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/work-experience");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await getResponse.Content.ReadFromJsonAsync<List<WorkExperienceContract>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Count.ShouldBeGreaterThanOrEqualTo(1);
		body[0].City.ShouldBe("Pune");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Update_Then_Verify_Count_And_Fields()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "WExpFields");

		var request = new List<WorkExperienceContract>
		{
			new()
			{
				MediumStageName = "Alpha School",
				Designation = "Vice Principal",
				Department = "Maths",
				StartDate = DateTime.UtcNow.AddYears(-6),
				EndDate = DateTime.UtcNow.AddYears(-4),
			},
			new()
			{
				MediumStageName = "Beta Academy",
				Designation = "HOD",
				Department = "Physics",
				StartDate = DateTime.UtcNow.AddYears(-4),
				EndDate = DateTime.UtcNow.AddYears(-2),
			},
			new()
			{
				MediumStageName = "Gamma Institute",
				Designation = "Teacher",
				Department = "Chemistry",
				StartDate = DateTime.UtcNow.AddYears(-2),
				EndDate = DateTime.UtcNow.AddMonths(-3),
			},
		};

		await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/work-experience", request, JsonOptions);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/work-experience");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await getResponse.Content.ReadFromJsonAsync<List<WorkExperienceContract>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Count.ShouldBe(3);
		body.ShouldContain(e => e.MediumStageName == "Alpha School");
		body.ShouldContain(e => e.MediumStageName == "Beta Academy");
		body.ShouldContain(e => e.MediumStageName == "Gamma Institute");
	}

	#endregion
}
