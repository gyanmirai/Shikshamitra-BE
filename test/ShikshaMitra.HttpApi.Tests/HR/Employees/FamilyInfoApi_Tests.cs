using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.FamilyInfo;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Employees;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class FamilyInfoApi_Tests : ShikshaMitraApiTestBase
{
	[Theory]
	[InlineData("family-info", "{\"fatherDetails\":{\"name\":\"Saved\"}}", "{}")]
	[InlineData("work-experience", "[{\"mediumStageName\":\"School\",\"designation\":\"Teacher\",\"startDate\":\"2020-01-01\"}]", "[]")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Replacing_a_profile_requires_the_revision_read_by_the_editor(string tab, string first, string clear)
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "Revision");
		var url = $"{BaseUrl}/{employee}/{tab}";
		async Task<HttpResponseMessage> PutAsync(string payload, string? revision)
		{
			using var message = new HttpRequestMessage(HttpMethod.Put, url)
			{
				Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json")
			};
			if (revision != null) message.Headers.IfMatch.ParseAdd(revision);
			return await Client.SendAsync(message);
		}

		using var read = await Client.GetAsync(url);
		var old = read.Headers.ETag!.Tag;
		using var missing = await PutAsync(first, null);
		((int)missing.StatusCode).ShouldBe(428);
		using var saved = await PutAsync(first, old);
		saved.IsSuccessStatusCode.ShouldBeTrue();
		var current = saved.Headers.ETag!.Tag;
		current.ShouldNotBe(old);
		using var stale = await PutAsync(clear, old);
		stale.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
		using var reread = await Client.GetAsync(url);
		reread.Headers.ETag!.Tag.ShouldBe(current);
		using var deleted = await PutAsync(clear, current);
		deleted.IsSuccessStatusCode.ShouldBeTrue();
		using var resurrect = await PutAsync(first, current);
		resurrect.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
	}

	private const string BaseUrl = "/api/employees";

	public FamilyInfoApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	[Theory]
	[InlineData(true, "India", "INDX")]
	[InlineData(false, "Gujarat", "GUJR")]
	[InlineData(true, "India", null)]
	[InlineData(false, null, "GJ")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Unstorable_Location_Before_Replacing_Family(
		bool country, string? name, string? code)
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "FamGeo");
		var path = $"{BaseUrl}/{id}/family-info";
		var request = new FamilyInfoRequest
		{
			FatherDetails = new FamilyMemberInfo { Name = "Saved" },
			MotherDetails = new FamilyMemberInfo
			{
				Name = "Mother",
				Country = new CountryInfo { Name = "India", IsoCode = "IND" },
				State = new StateInfo { Name = "Gujarat", IsoCode = "GJ" }
			}
		};
		using var initial = await Client.PutCurrentProfileAsync(path, request, JsonOptions);
		initial.StatusCode.ShouldBe(HttpStatusCode.NoContent);
		request.FatherDetails.Name = "Changed";
		if (country)
			request.MotherDetails.Country = new CountryInfo { Name = name, IsoCode = code };
		else
			request.MotherDetails.State = new StateInfo { Name = name, IsoCode = code };

		using var rejected = await Client.PutCurrentProfileAsync(path, request, JsonOptions);
		var location = country ? "Country" : "State";
		var field = name == null ? "Name" : "IsoCode";
		await rejected.ShouldRejectFieldsAsync($"MotherDetails.{location}.{field}");
		var saved = await GetAndReadAsync<FamilyInfoResponse>(path);
		saved.FatherDetails!.Name.ShouldBe("Saved");
		saved.MotherDetails!.Country!.IsoCode.ShouldBe("IND");
		saved.MotherDetails.State!.IsoCode.ShouldBe("GJ");
	}

	#region Tier 0 — Critical

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Unnamed_Member_Without_Changing_Other_Contacts()
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "FamPartial");
		var path = $"{BaseUrl}/{id}/family-info";
		var request = new FamilyInfoRequest
		{
			FatherDetails = new FamilyMemberInfo { Name = "Saved Father" },
			MotherDetails = new FamilyMemberInfo { Name = "Saved Mother", MobileNo = "9876543210" },
			SpouseDetails = new FamilyMemberInfo { Name = "Saved Spouse" }
		};
		(await Client.PutCurrentProfileAsync(path, request, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

		request.FatherDetails.Name = "Changed Father";
		request.MotherDetails.Name = "  ";
		request.SpouseDetails = null;
		using var rejected = await Client.PutCurrentProfileAsync(path, request, JsonOptions);
		rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await rejected.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.FamilyMemberNameRequired);

		var saved = await GetAndReadAsync<FamilyInfoResponse>(path);
		saved.FatherDetails!.Name.ShouldBe("Saved Father");
		saved.MotherDetails!.Name.ShouldBe("Saved Mother");
		saved.MotherDetails.MobileNo.ShouldBe("9876543210");
		saved.SpouseDetails!.Name.ShouldBe("Saved Spouse");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Family_Info()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "FamGet");

		var response = await Client.GetAsync($"{BaseUrl}/{empId}/family-info");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Update_Family_Info()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "FamPut");

		var request = new FamilyInfoRequest
		{
			FatherDetails = new FamilyMemberInfo
			{
				Name = "Rajesh Kumar",
				Occupation = "Teacher",
				MobileNo = "9876543210",
			},
			MotherDetails = new FamilyMemberInfo
			{
				Name = "Sunita Devi",
				Occupation = "Homemaker",
			},
		};

		var response = await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/family-info", request, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Forbid_Non_Hr_User_From_Updating_Family_Info()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "FamAuth");
		using var nonHrClient = Factory.CreateClient();
		nonHrClient.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		nonHrClient.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");

		var response = await nonHrClient.PutCurrentProfileAsync(
			$"{BaseUrl}/{empId}/family-info",
			new FamilyInfoRequest
			{
				FatherDetails = new FamilyMemberInfo
				{
					Name = "Rajesh Kumar",
					MobileNo = "9876543210",
				},
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	#endregion

	#region Tier 1 — Important

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Error_For_Nonexistent_Employee()
	{
		var response = await Client.GetAsync($"{BaseUrl}/{Guid.NewGuid()}/family-info");

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Field_Level_Validation_Errors_For_Invalid_Request()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "FamVal");
		var url = $"{BaseUrl}/{empId}/family-info";
		var existing = new FamilyInfoRequest { FatherDetails = new FamilyMemberInfo { Name = "Existing parent" } };
		(await Client.PutCurrentProfileAsync(url, existing, JsonOptions)).EnsureSuccessStatusCode();
		var before = await Client.GetStringAsync(url);

		var request = new FamilyInfoRequest
		{
			FatherDetails = new FamilyMemberInfo
			{
				Name = new string('A', 257),
			},
		};

		var response = await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/family-info", request, JsonOptions);
		await response.ShouldRejectFieldsAsync("FatherDetails.Name");
		(await Client.GetStringAsync(url)).ShouldBe(before);

		response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");

		var json = await response.Content.ReadAsStringAsync();
		using var document = JsonDocument.Parse(json);
		var root = document.RootElement;

		root.GetProperty("status").GetInt32().ShouldBe((int)HttpStatusCode.BadRequest);
		var errors = root.GetProperty("errors");
		errors.ValueKind.ShouldBe(JsonValueKind.Object);

		var keys = errors.EnumerateObject()
			.Select(e => e.Name)
			.ToList();
		keys.Any(k => k.Contains("name", StringComparison.OrdinalIgnoreCase)).ShouldBeTrue();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Accept_Blank_Nested_Country_State_Fields()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "FamNestedVal");

		var request = new FamilyInfoRequest
		{
			FatherDetails = new FamilyMemberInfo
			{
				Name = "Father",
				Country = new CountryInfo
				{
					Name = string.Empty,
					IsoCode = string.Empty
				},
				State = new StateInfo
				{
					Name = string.Empty,
					IsoCode = string.Empty
				}
			}
		};

		var response = await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/family-info", request, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
	}

	#endregion

	#region Tier 2 — Extended

	[Theory]
	[InlineData("NOT-A-PHONE", "395001", HRErrorCodes.FamilyContactInvalid)]
	[InlineData("9876543210", "ABCDE", HRErrorCodes.FamilyPincodeInvalid)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Invalid_Family_Contact_Without_Changing_Previous_Records(
		string mobile, string pincode, string expectedError)
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "FamFormat");
		var path = $"{BaseUrl}/{empId}/family-info";
		var original = new FamilyInfoRequest
		{
			FatherDetails = new FamilyMemberInfo { Name = "Original Father", MobileNo = "+91 98765 43210", Pincode = "395001" },
			MotherDetails = new FamilyMemberInfo { Name = "Original Mother" }
		};
		(await Client.PutCurrentProfileAsync(path, original, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

		var invalid = new FamilyInfoRequest
		{
			FatherDetails = new FamilyMemberInfo { Name = "Changed Father" },
			MotherDetails = new FamilyMemberInfo { Name = "Invalid Mother", MobileNo = mobile, Pincode = pincode }
		};
		using var response = await Client.PutCurrentProfileAsync(path, invalid, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await response.Content.ReadAsStringAsync()).ShouldContain(expectedError);

		var saved = await GetAndReadAsync<FamilyInfoResponse>(path);
		saved.FatherDetails!.Name.ShouldBe("Original Father");
		saved.FatherDetails.MobileNo.ShouldBe("+91 98765 43210");
		saved.FatherDetails.Pincode.ShouldBe("395001");
		saved.MotherDetails!.Name.ShouldBe("Original Mother");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Update_Then_Verify_Family_Info()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "FamVerify");

		var request = new FamilyInfoRequest
		{
			FatherDetails = new FamilyMemberInfo
			{
				Name = "Verification Father",
				Occupation = "Engineer",
				MobileNo = "9988776655",
			},
			SpouseDetails = new FamilyMemberInfo
			{
				Name = "Verification Spouse",
				Occupation = "Doctor",
			},
		};

		await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/family-info", request, JsonOptions);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/family-info");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await getResponse.Content.ReadFromJsonAsync<FamilyInfoResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.FatherDetails.ShouldNotBeNull();
		body.FatherDetails.Name.ShouldBe("Verification Father");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Update_All_Three_Family_Members_With_Full_Address()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "FamAll");

		var request = new FamilyInfoRequest
		{
			FatherDetails = new FamilyMemberInfo
			{
				Name = "Test Father",
				Occupation = "Teacher",
				MobileNo = "9876543210",
				Address1 = "123 Father Street",
				City = "Delhi",
				Pincode = "110001",
				Country = new CountryInfo { Name = "India", IsoCode = "IN" },
				State = new StateInfo { Name = "Delhi", IsoCode = "DL" },
			},
			MotherDetails = new FamilyMemberInfo
			{
				Name = "Test Mother",
				Occupation = "Doctor",
				MobileNo = "9876543211",
				Address1 = "123 Mother Street",
				City = "Mumbai",
				Pincode = "400001",
			},
			SpouseDetails = new FamilyMemberInfo
			{
				Name = "Test Spouse",
				Occupation = "Engineer",
				MobileNo = "9876543212",
				Address1 = "456 Spouse Avenue",
				City = "Pune",
				Pincode = "411001",
			},
		};

		var response = await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/family-info", request, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.NoContent);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/family-info");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await getResponse.Content.ReadFromJsonAsync<FamilyInfoResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.FatherDetails.ShouldNotBeNull();
		body.FatherDetails.Name.ShouldBe("Test Father");
		body.FatherDetails.City.ShouldBe("Delhi");
		body.MotherDetails.ShouldNotBeNull();
		body.MotherDetails.Name.ShouldBe("Test Mother");
		body.SpouseDetails.ShouldNotBeNull();
		body.SpouseDetails.Name.ShouldBe("Test Spouse");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Clear_Family_Info_With_Empty_Request()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "FamClear");

		var populateRequest = new FamilyInfoRequest
		{
			FatherDetails = new FamilyMemberInfo { Name = "Father To Clear", Occupation = "Worker" },
		};
		await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/family-info", populateRequest, JsonOptions);

		var clearRequest = new FamilyInfoRequest();
		var response = await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/family-info", clearRequest, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Verify_Address_Fields_RoundTrip()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "FamAddr");

		var request = new FamilyInfoRequest
		{
			FatherDetails = new FamilyMemberInfo
			{
				Name = "Address Father",
				Address1 = "Line 1",
				Address2 = "Line 2",
				Address3 = "Line 3",
				Country = new CountryInfo { Name = "India", IsoCode = "IN" },
				State = new StateInfo { Name = "Karnataka", IsoCode = "KA" },
				City = "Bangalore",
				Pincode = "560001",
			},
		};

		await Client.PutCurrentProfileAsync($"{BaseUrl}/{empId}/family-info", request, JsonOptions);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/family-info");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await getResponse.Content.ReadFromJsonAsync<FamilyInfoResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.FatherDetails.ShouldNotBeNull();
		body.FatherDetails.Address1.ShouldBe("Line 1");
		body.FatherDetails.Address2.ShouldBe("Line 2");
		body.FatherDetails.Address3.ShouldBe("Line 3");
		body.FatherDetails.City.ShouldBe("Bangalore");
		body.FatherDetails.Pincode.ShouldBe("560001");
	}

	#endregion
}
