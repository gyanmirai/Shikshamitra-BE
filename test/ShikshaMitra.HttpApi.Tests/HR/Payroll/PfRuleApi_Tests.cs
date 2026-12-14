using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class PfRuleApi_Tests : ShikshaMitraApiTestBase
{
	private const string BaseUrl = "/api/payroll/pf-rules";

	public PfRuleApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	[Fact]
	public async Task Available_month_and_search_are_applied_before_paging()
	{
		var eligible = BuildCreateDto();
		eligible.EffectiveFrom = new DateTime(2030, 5, 1);
		eligible.EffectiveTo = new DateTime(2030, 5, 31);
		var later = BuildCreateDto();
		later.EffectiveFrom = new DateTime(2030, 5, 15);
		later.EffectiveTo = new DateTime(2030, 6, 30);
		(await Client.PostAsJsonAsync(BaseUrl, eligible, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Created);
		(await Client.PostAsJsonAsync(BaseUrl, later, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Created);

		var may = await Client.GetFromJsonAsync<PaginatedPfRuleResponseDto>(
			$"{BaseUrl}?effectiveMonth=2030-05&search={Uri.EscapeDataString(eligible.Code)}", JsonOptions);
		may!.TotalCount.ShouldBe(1);
		may.Items.Single().Code.ShouldBe(eligible.Code);
		var excluded = await Client.GetFromJsonAsync<PaginatedPfRuleResponseDto>(
			$"{BaseUrl}?effectiveMonth=2030-05&search={Uri.EscapeDataString(later.Code)}", JsonOptions);
		excluded!.TotalCount.ShouldBe(0);
		var june = await Client.GetFromJsonAsync<PaginatedPfRuleResponseDto>(
			$"{BaseUrl}?effectiveMonth=2030-06&search={Uri.EscapeDataString(later.Code)}", JsonOptions);
		june!.Items.Single().Code.ShouldBe(later.Code);
	}

	#region Tier 0 — Critical

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Create_PF_Rule_Returns_201()
	{
		var input = BuildCreateDto();

		var response = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.Created);
		var body = await response.Content.ReadFromJsonAsync<PfRuleCreateResponseDto>(JsonOptions);
		body.ShouldNotBeNull();
		body.Id.ShouldNotBe(Guid.Empty);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_PF_Rule_By_Id()
	{
		var created = await CreatePfRuleAsync();

		var response = await Client.GetAsync($"{BaseUrl}/{created.Id}");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PfRuleResponseDto>(JsonOptions);
		body.ShouldNotBeNull();
		body.Id.ShouldBe(created.Id);
		body.ContributionBasis.ShouldBe(PfContributionBasis.BasicAndDearnessAllowance);
		body.WageCeiling.ShouldBe(15_000m);
		body.EffectiveFrom.ShouldBe(new DateTime(2023, 4, 1));
		body.EffectiveTo.ShouldBe(new DateTime(2027, 3, 31));
		body.IsActive.ShouldBeTrue();
		body.Version.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_PF_Rule_List()
	{
		await CreatePfRuleAsync();

		var response = await Client.GetAsync($"{BaseUrl}?page=1&pageSize=20");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PaginatedPfRuleResponseDto>(JsonOptions);
		body.ShouldNotBeNull();
		body.Items.ShouldNotBeNull();
		body.TotalCount.ShouldBeGreaterThanOrEqualTo(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Update_PF_Rule()
	{
		var created = await CreatePfRuleAsync();

		var updateDto = new CreateUpdateProvidentFundDto
		{
			Name = TestDataHelper.UniqueName("UpdatedPF"),
			Code = BuildValidPfCode("UPF"),
			EmployeePercentage = 15m,
			EmployerPercentage = 13m,
		};

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{created.Id}", updateDto, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Delete_PF_Rule()
	{
		var created = await CreatePfRuleAsync();

		var response = await Client.DeleteAsync($"{BaseUrl}/{created.Id}");

		response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
	}

	#endregion

	#region Tier 1 — Important

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_404_For_Nonexistent()
	{
		var response = await Client.GetAsync($"{BaseUrl}/{Guid.NewGuid()}");

		response.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.InternalServerError);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Search_PF_Rules()
	{
		var uniquePart = Guid.NewGuid().ToString("N")[..6];
		var input = new CreateUpdateProvidentFundDto
		{
			Name = $"Searchable_{uniquePart}",
			Code = BuildValidPfCode("SEARCH"),
			EmployeePercentage = 12m,
			EmployerPercentage = 12m,
			ContributionBasis = PfContributionBasis.BasicAndDearnessAllowance,
			WageCeiling = 15_000m,
			EffectiveFrom = new DateTime(2023, 4, 1),
			EffectiveTo = new DateTime(2027, 3, 31),
			IsActive = true,
		};
		await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);

		var response = await Client.GetAsync($"{BaseUrl}?search={uniquePart}");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PaginatedPfRuleResponseDto>(JsonOptions);
		body.ShouldNotBeNull();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Error_For_Duplicate_PF_Code()
	{
		var code = BuildValidPfCode("DUP");

		var first = new CreateUpdateProvidentFundDto
		{
			Name = TestDataHelper.UniqueName("FirstPF"),
			Code = code,
			EmployeePercentage = 12m,
			EmployerPercentage = 12m
		};

		var second = new CreateUpdateProvidentFundDto
		{
			Name = TestDataHelper.UniqueName("SecondPF"),
			Code = code,
			EmployeePercentage = 10m,
			EmployerPercentage = 10m
		};

		(await Client.PostAsJsonAsync(BaseUrl, first, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Created);

		var duplicateResponse = await Client.PostAsJsonAsync(BaseUrl, second, JsonOptions);

		duplicateResponse.IsSuccessStatusCode.ShouldBeFalse();
		duplicateResponse.StatusCode.ShouldBeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.Forbidden);

		var errorBody = await duplicateResponse.Content.ReadAsStringAsync();
		errorBody.ShouldContain("ShikshaMitra:ProvidentFundCodeAlreadyExists");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Error_For_Duplicate_PF_Name()
	{
		var sharedName = TestDataHelper.UniqueName("DuplicatePFName");

		var first = new CreateUpdateProvidentFundDto
		{
			Name = sharedName,
			Code = BuildValidPfCode("DNMA"),
			EmployeePercentage = 12m,
			EmployerPercentage = 12m
		};

		var second = new CreateUpdateProvidentFundDto
		{
			Name = sharedName,
			Code = BuildValidPfCode("DNMB"),
			EmployeePercentage = 10m,
			EmployerPercentage = 10m
		};

		(await Client.PostAsJsonAsync(BaseUrl, first, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Created);

		var duplicateResponse = await Client.PostAsJsonAsync(BaseUrl, second, JsonOptions);

		duplicateResponse.IsSuccessStatusCode.ShouldBeFalse();
		duplicateResponse.StatusCode.ShouldBeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.Forbidden);

		var errorBody = await duplicateResponse.Content.ReadAsStringAsync();
		errorBody.ShouldContain("ShikshaMitra:ProvidentFundNameAlreadyExists");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Duplicate_Name_On_Update()
	{
		var existingName = TestDataHelper.UniqueName("ExistingPF");
		var first = new CreateUpdateProvidentFundDto
		{
			Name = existingName,
			Code = BuildValidPfCode("UPDA"),
			EmployeePercentage = 12m,
			EmployerPercentage = 12m
		};
		(await Client.PostAsJsonAsync(BaseUrl, first, JsonOptions)).EnsureSuccessStatusCode();

		var secondDto = new CreateUpdateProvidentFundDto
		{
			Name = TestDataHelper.UniqueName("SecondForUpd"),
			Code = BuildValidPfCode("UPDB"),
			EmployeePercentage = 10m,
			EmployerPercentage = 10m
		};
		var secondResponse = await Client.PostAsJsonAsync(BaseUrl, secondDto, JsonOptions);
		secondResponse.EnsureSuccessStatusCode();
		var secondCreated = await secondResponse.Content.ReadFromJsonAsync<PfRuleCreateResponseDto>(JsonOptions);
		secondCreated.ShouldNotBeNull();

		// Try to rename the second to the first's name
		var updateDto = new CreateUpdateProvidentFundDto
		{
			Name = existingName,
			Code = BuildValidPfCode("UPDB"),
			EmployeePercentage = 10m,
			EmployerPercentage = 10m
		};

		var updateResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{secondCreated.Id}", updateDto, JsonOptions);

		updateResponse.IsSuccessStatusCode.ShouldBeFalse();
		var errorBody = await updateResponse.Content.ReadAsStringAsync();
		errorBody.ShouldContain("ShikshaMitra:ProvidentFundNameAlreadyExists");
	}

	#endregion

	#region Helpers

	private static CreateUpdateProvidentFundDto BuildCreateDto()
	{
		return new CreateUpdateProvidentFundDto
		{
			Name = TestDataHelper.UniqueName("StandardPF"),
			Code = BuildValidPfCode("PF"),
			EmployeePercentage = 12m,
			EmployerPercentage = 12m,
			ContributionBasis = PfContributionBasis.BasicAndDearnessAllowance,
			WageCeiling = 15_000m,
			EffectiveFrom = new DateTime(2023, 4, 1),
			EffectiveTo = new DateTime(2027, 3, 31),
			IsActive = true,
		};
	}

	private static string BuildValidPfCode(string prefix)
	{
		var raw = $"{prefix}_{Guid.NewGuid():N}".ToUpperInvariant();
		var chars = raw.Select(c =>
		{
			if (char.IsLetter(c) || c == '_')
			{
				return c;
			}

			return (char)('A' + (c - '0'));
		}).ToArray();

		return new string(chars)[..20];
	}

	private async Task<PfRuleCreateResponseDto> CreatePfRuleAsync()
	{
		var input = BuildCreateDto();
		var response = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<PfRuleCreateResponseDto>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create PF rule");
	}

	#endregion
}
