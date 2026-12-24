using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

public partial class RunPayrollApi_Tests
{
	[PayrollWorkflowPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Salary_Tds_rejects_incorrect_amounts_and_duplicate_monthly_postings()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var employee = await EmployeeTestHelper.CreateEmployeeAsync(
			Client,
			"PayrollTdsAllocation",
			dateOfJoining: new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);

		await AssignSalaryStructureAsync(employee.Id, "TdsAllocation", earningAmount: 25000m, useMasterComponents: false);
		await SeedAttendanceOnDateAsync(employee.Id, new DateOnly(2026, 6, 4));
		await CompleteMonthAsync(employee.Id, new DateOnly(2026, 6, 4));

		var firstPreview = await GetPayrollPreviewAsync("2026-06", forceRefresh: true);
		var firstItem = firstPreview.Items.Single(x => x.EmployeeId == employee.Id);

		var reviewResponse = await Client.PostAsJsonAsync(
			ReviewUrl,
			new PayrollRunReviewRequest
			{
				Month = "2026-06",
				PreviewRunId = LastPreviewId("2026-06"),
				EmployeeIds = new List<Guid> { employee.Id }
			},
			JsonOptions);
		var reviewBody = await reviewResponse.Content.ReadAsStringAsync();
		reviewResponse.StatusCode.ShouldBe(HttpStatusCode.OK, reviewBody);
		await MarkPayrollSnapshotReviewedAsync(employee.Id, "2026-06");

		async Task<HttpResponseMessage> PostAsync(decimal amount) =>
			await Client.PostAsJsonAsync($"{BaseUrl}/adjustments", new
			{
				Month = "2026-06", EmployeeId = employee.Id, Name = "TDS", Amount = amount,
				IsEarning = false, Reason = "Salary income",
				SalaryTds = new { AnnualSalary = 1675000m, PriorWithholding = 24800m, ConfirmedResidentSalaryOnly = true }
			}, JsonOptions);

		using var omitted = await Client.PostAsJsonAsync($"{BaseUrl}/adjustments", new
		{
			Month = "2026-06", EmployeeId = employee.Id, Name = "TDS", Amount = 12480m,
			IsEarning = false, Reason = "Salary income",
			SalaryTds = new { AnnualSalary = 1675000m, ConfirmedResidentSalaryOnly = true }
		}, JsonOptions);
		omitted.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var tampered = await PostAsync(1m);
		tampered.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		// Annual liability 124800 less 24800 already withheld, across June through March.
		using var posted = await PostAsync(10000m);
		posted.StatusCode.ShouldBe(HttpStatusCode.OK, await posted.Content.ReadAsStringAsync());
		var item = (await GetPayrollPreviewAsync("2026-06", forceRefresh: true)).Items.Single(x => x.EmployeeId == employee.Id);
		item.DeductionComponents.Single(x => x.Name == "TDS").Amount.ShouldBe(10000m);
		item.NetPay.ShouldBe(firstItem.NetPay - 10000m);
		await MarkPayrollSnapshotReviewedAsync(employee.Id, "2026-06");
		using var repeated = await PostAsync(10000m);
		repeated.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}
}
