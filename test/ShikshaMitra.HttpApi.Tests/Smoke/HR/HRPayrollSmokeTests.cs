using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Smoke.HR;

[TestModule(TestTraits.Modules.HR)]
[TestTier(TestTraits.Tiers.Smoke)]
public class HRPayrollSmokeTests : ShikshaMitraSmokeTestBase
{
	private const string EarningComponentsUrl = "/api/payroll/earning-components";
	private const string DeductionComponentsUrl = "/api/payroll/deduction-components";

	[SmokeFact]
	public async Task Smoke_Earning_Components_List_Should_Return_200()
	{
		await AuthenticateAsync();

		var response = await Client.GetAsync($"{EarningComponentsUrl}?page=1&pageSize=5");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<EarningComponentPaginatedResponseDto>();
		body.ShouldNotBeNull();
	}

	[SmokeFact]
	public async Task Smoke_Deduction_Components_List_Should_Return_200()
	{
		await AuthenticateAsync();

		var response = await Client.GetAsync($"{DeductionComponentsUrl}?page=1&pageSize=5");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<DeductionComponentPaginatedResponseDto>();
		body.ShouldNotBeNull();
	}

	[SmokeFact]
	public async Task Smoke_Unauthenticated_Request_Should_Return_401()
	{
		var plainClient = new System.Net.Http.HttpClient(
			new System.Net.Http.HttpClientHandler
			{
				ServerCertificateCustomValidationCallback =
					System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
			})
		{
			BaseAddress = Client.BaseAddress
		};

		var response = await plainClient.GetAsync($"{EarningComponentsUrl}?page=1&pageSize=5");

		response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		plainClient.Dispose();
	}
}
