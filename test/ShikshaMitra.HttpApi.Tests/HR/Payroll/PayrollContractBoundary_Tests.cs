using System;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name), TestModule(TestTraits.Modules.HR)]
public class PayrollContractBoundary_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Same_salary_band_in_two_states_is_independent()
	{
		const string url = "/api/payroll/professional-taxes";
		var rule = new CreateUpdateProfessionalTaxDto
		{
			JurisdictionCode = "IN-KA", EffectiveFrom = new DateTime(2042, 1, 1),
			EffectiveTo = new DateTime(2042, 1, 31), FromSalary = 10000m, ToSalary = 20000m, TaxAmount = 100m
		};
		var first = await PostAndReadAsync<ProfessionalTaxDto>(url, rule);
		first.JurisdictionCode.ShouldBe("IN-KA");
		rule.JurisdictionCode = "IN-MH";
		rule.TaxAmount = 175m;
		var second = await PostAndReadAsync<ProfessionalTaxDto>(url, rule);
		second.JurisdictionCode.ShouldBe("IN-MH");
		second.Id.ShouldNotBe(first.Id);
		(await Client.PostAsJsonAsync(url, rule, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		rule.JurisdictionCode = "IN-XX";
		(await Client.PostAsJsonAsync(url, rule, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public void Payroll_amounts_retain_paise_through_the_register_contract()
	{
		const decimal expected = 90071992547409.91m;
		var row = JsonSerializer.Deserialize<RunPayrollItem>("""{"NetPay":90071992547409.91,"TotalDeduction":0.11}""")!;
		var result = JsonSerializer.SerializeToElement(row);
		result.GetProperty("NetPay").GetDecimal().ShouldBe(expected);
		result.GetProperty("TotalEarnings").GetDecimal().ShouldBe(expected + 0.11m);
	}
}
