using System;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;
using static ShikshaMitra.HR.Payroll.EsiPayrollWorkflowScenario;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
[Trait("Database", "PostgreSQL")]
public class PayrollMixedClose_Tests
{
	[PayrollRegistrationPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Reviewed_withholding_and_recovery_remain_distinct_from_preview_through_paged_payment_selection()
	{
		using var factory = new PayslipPostgresTestFactory();
		var workflow = new EsiPayrollWorkflowScenario(factory);
		var api = workflow.Api;
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(factory);
		await PayrollTestHelper.SetSchoolProfileForTestAsync(factory, "Synthetic Mixed School", "Synthetic Road, Ahmedabad, Gujarat");
		await workflow.ConfigureAsync(false);
		var now = DateTime.UtcNow;
		var period = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		var month = period.ToString("yyyy-MM");

		// Both have a full month and 200 professional tax. These amounts are independent of the payroll calculators.
		var advance = await AddAsync("Recovery", 20000, "Advance recovery", 123, manual: false);
		var withheld = await AddAsync("Withholding", 32000, "Reviewed withholding", 500, manual: true);
		var employeeIds = new[] { advance, withheld };
		var run = await workflow.CalculateWithTdsReviewAsync(period, employeeIds);
		var previewRunId = run.Id;
		(await workflow.EmployeeAsync(run.Id, advance)).NetPay.ShouldBe(19677m);
		(await workflow.EmployeeAsync(run.Id, withheld)).NetPay.ShouldBe(31300m);
		const string route = "/api/payroll/run";
		await RequireSuccess(await api.PostAsJsonAsync($"{route}/reviews", new { month, previewRunId, employeeIds }));
		var bankAccountId = await PayrollTestHelper.CreatePayrollBankForMonthAsync(factory, api, period);
		var command = new { month, previewRunId, employeeIds, bankAccountId, operationId = Guid.NewGuid() };
		using var close = await api.PostAsJsonAsync(route, command);
		await RequireSuccess(close);
		var receipt = (await close.Content.ReadFromJsonAsync<PayrollLockResponse>())!;
		receipt.EmployeesProcessed.ShouldBe(2);
		receipt.EmployeesFailed.ShouldBe(0);
		using var retry = await api.PostAsJsonAsync(route, command);
		await RequireSuccess(retry);
		(await retry.Content.ReadAsStringAsync()).ShouldBe(await close.Content.ReadAsStringAsync());

		const string payments = "/api/payroll/salary-payments";
		var first = await PageAsync(0);
		var second = await PageAsync(1);
		first.TotalCount.ShouldBe(2);
		first.Summary.ShouldBe(new SalaryPaymentSummaryDto(2, 0, 0, 50977m, 0, 0));
		second.Summary.ShouldBe(first.Summary);
		var rows = new[] { first.Items.Single(), second.Items.Single() };
		using var selection = await api.PostAsJsonAsync($"{payments}/selection", new { monthYear = month });
		await RequireSuccess(selection);
		var selected = (await selection.Content.ReadFromJsonAsync<SalaryPaymentSelectionDto>())!;
		selected.Items.Select(x => x.DocumentId).Order().ShouldBe(rows.Select(x => x.DocumentId).Order());
		selected.Items.Sum(x => x.NetPay).ShouldBe(50977m);
		foreach (var id in employeeIds)
		{
			var slip = await api.GetFromJsonAsync<SalarySlipResponse>($"/api/payroll/salary-slips?employeeId={id}&monthYear={month}");
			slip!.NetPay.ShouldBe(id == advance ? 19677m : 31300m);
			rows.Single(x => x.EmployeeId == id).NetPay.ShouldBe(slip.NetPay);
		}

		async Task<SalaryPaymentMonthDto> PageAsync(int skip) =>
			(await api.GetFromJsonAsync<SalaryPaymentMonthDto>($"{payments}?monthYear={month}&status=unpaid&skipCount={skip}&maxResultCount=1"))!;

		async Task<Guid> AddAsync(string staff, decimal gross, string name, decimal amount, bool manual)
		{
			var employee = await EmployeeTestHelper.CreateEmployeeAsync(api, staff, dateOfJoining: period);
			await workflow.SaveCompensationAsync(employee.Id, period, "GROSS", gross);
			await RequireSuccess(await workflow.ActivateAsync(employee.Id));
			await workflow.SeedAttendanceAsync(employee.Id, period);
			var before = await workflow.CalculateWithTdsReviewAsync(period, employee.Id);
			await workflow.ReviewAsync(before.Id, employee.Id, period);
			await RequireSuccess(await api.PostAsJsonAsync("/api/payroll/run/adjustments", new
			{
				month, employeeId = employee.Id, name, amount, isEarning = false, isManualSalaryTds = manual,
				reason = "Reviewed synthetic payroll input"
			}));
			return employee.Id;
		}
	}
}
