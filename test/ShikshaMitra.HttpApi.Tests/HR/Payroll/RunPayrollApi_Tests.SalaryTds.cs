using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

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

		var preview = await PreviewTdsAsync("2026-06", 1675000m, 24800m);
		preview.MonthlyTax.ShouldBe(10000m);
		preview.AnnualTax.ShouldBe(124800m);
		preview.RuleId.ShouldNotBeNull();
		async Task<HttpResponseMessage> PostAsync(decimal amount, Guid? ruleId = null) =>
			await Client.PostAsJsonAsync($"{BaseUrl}/adjustments", new
			{
				Month = "2026-06", EmployeeId = employee.Id, Name = "TDS", Amount = amount,
				IsEarning = false, Reason = "Salary income",
				SalaryTds = new { AnnualSalary = 1675000m, PriorWithholding = 24800m, ConfirmedResidentSalaryOnly = true, RuleId = ruleId ?? preview.RuleId }
			}, JsonOptions);

		using var omitted = await Client.PostAsJsonAsync($"{BaseUrl}/adjustments", new
		{
			Month = "2026-06", EmployeeId = employee.Id, Name = "TDS", Amount = 12480m,
			IsEarning = false, Reason = "Salary income",
			SalaryTds = new { AnnualSalary = 1675000m, ConfirmedResidentSalaryOnly = true, RuleId = preview.RuleId }
		}, JsonOptions);
		omitted.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var noRevision = await Client.PostAsJsonAsync($"{BaseUrl}/adjustments", new
		{
			Month = "2026-06", EmployeeId = employee.Id, Name = "TDS", Amount = 10000m,
			IsEarning = false, Reason = "Salary income",
			SalaryTds = new { AnnualSalary = 1675000m, PriorWithholding = 24800m, ConfirmedResidentSalaryOnly = true }
		}, JsonOptions);
		noRevision.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var tampered = await PostAsync(1m);
		tampered.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		// Annual liability 124800 less 24800 already withheld, across June through March.
		using var stale = await PostAsync(10000m, Guid.NewGuid());
		stale.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var posted = await PostAsync(10000m);
		posted.StatusCode.ShouldBe(HttpStatusCode.OK, await posted.Content.ReadAsStringAsync());
		var item = (await GetPayrollPreviewAsync("2026-06", forceRefresh: true)).Items.Single(x => x.EmployeeId == employee.Id);
		item.DeductionComponents.Single(x => x.Name == "TDS").Amount.ShouldBe(10000m);
		item.NetPay.ShouldBe(firstItem.NetPay - 10000m);
		await MarkPayrollSnapshotReviewedAsync(employee.Id, "2026-06");
		using var repeated = await PostAsync(10000m);
		repeated.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[PayrollWorkflowPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Missing_tds_blocks_locking_until_tds_is_added_or_a_reason_is_recorded()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var taxed = await CreateSalariedEmployeeAsync("TdsMissing", 150000m);
		var untaxed = await CreateSalariedEmployeeAsync("TdsNotDue", 100000m);
		await PrepareMonthAsync(new DateOnly(2026, 6, 4), taxed, untaxed);

		// 150000 a month from June to March is 1500000, above the 1275000 where tax starts.
		await ReviewAsync(taxed, "2026-06");
		using (var locked = await LockAsync(taxed, "2026-06"))
		{
			locked.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await locked.Content.ReadAsStringAsync());
			(await locked.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayrollBlockingIssuesBeforeLock);
		}
		(await IssuesAsync(taxed, "2026-06")).ShouldContain("TDS_REVIEW_REQUIRED");
		(await IssuesAsync(untaxed, "2026-06")).ShouldNotContain("TDS_REVIEW_REQUIRED");

		(await DecideAsync(Client, taxed, "2026-06", " ")).ShouldBe(HttpStatusCode.BadRequest);
		(await DecideAsync(Client, untaxed, "2026-06", "Nothing to review")).ShouldBe(HttpStatusCode.BadRequest);
		using var viewer = Factory.CreateClient();
		viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View);
		(await DecideAsync(viewer, taxed, "2026-06", "Not allowed")).ShouldBe(HttpStatusCode.Forbidden);
		using var otherSchool = await Factory.CreateOtherSchoolAdminAsync();
		(await DecideAsync(otherSchool, taxed, "2026-06", "Another school")).ShouldNotBe(HttpStatusCode.NoContent);
		(await IssuesAsync(taxed, "2026-06")).ShouldContain("TDS_REVIEW_REQUIRED");
		(await DecideAsync(Client, taxed, "2026-06", "Previous employer certificate shows no tax due")).ShouldBe(HttpStatusCode.NoContent);
		(await DecideAsync(Client, taxed, "2026-06", "Previous employer certificate shows no tax due")).ShouldBe(HttpStatusCode.NoContent);
		(await CountDecisionAuditsAsync(taxed)).ShouldBe(1);
		(await IssuesAsync(taxed, "2026-06")).ShouldNotContain("TDS_REVIEW_REQUIRED");
		await ReviewAsync(taxed, "2026-06");
		using (var locked = await LockAsync(taxed, "2026-06"))
			locked.StatusCode.ShouldBe(HttpStatusCode.OK, await locked.Content.ReadAsStringAsync());

		// The decision lasts for the tax year at the same salary.
		await PrepareMonthAsync(new DateOnly(2026, 7, 6), taxed);
		(await IssuesAsync(taxed, "2026-07")).ShouldNotContain("TDS_REVIEW_REQUIRED");

		// A higher salary reopens the review, and a TDS deduction clears it.
		await AssignSalaryStructureAsync(taxed, "TdsRaised", earningAmount: 200000m, useMasterComponents: false);
		(await IssuesAsync(taxed, "2026-07")).ShouldContain("TDS_REVIEW_REQUIRED");
		await ReviewAsync(taxed, "2026-07");
		using (var added = await Client.PostAsJsonAsync($"{BaseUrl}/adjustments", new
		{
			Month = "2026-07", EmployeeId = taxed, Name = "TDS", IsManualSalaryTds = true, Amount = 500m, IsEarning = false, Reason = "Verified manually"
		}, JsonOptions))
			added.StatusCode.ShouldBe(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());
		(await IssuesAsync(taxed, "2026-07")).Where(PayrollLockPreconditionGuard.IsBlockingLockIssue).ShouldBeEmpty();
		await ReviewAsync(taxed, "2026-07");
		using (var locked = await LockAsync(taxed, "2026-07"))
			locked.StatusCode.ShouldBe(HttpStatusCode.OK, await locked.Content.ReadAsStringAsync());
	}

	[PayrollWorkflowPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Issuing_an_earlier_month_requires_a_new_tds_check_before_the_next_lock()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateSalariedEmployeeAsync("TdsEarlierMonth", 150000m);
		// One paid day in July and eight full months stay below 1275000 while June is unpaid.
		await PrepareMonthAsync(new DateOnly(2026, 7, 6), employee);
		(await IssuesAsync(employee, "2026-07")).ShouldNotContain("TDS_REVIEW_REQUIRED");
		await ReviewAsync(employee, "2026-07");

		foreach (var day in Enumerable.Range(1, 30).Where(day => day != 4)) await SeedAttendanceOnDateAsync(employee, new DateOnly(2026, 6, day));
		await PrepareMonthAsync(new DateOnly(2026, 6, 4), employee);
		await ReviewAsync(employee, "2026-06");
		using (var added = await Client.PostAsJsonAsync($"{BaseUrl}/adjustments", new
		{
			Month = "2026-06", EmployeeId = employee, Name = "TDS", IsManualSalaryTds = true, Amount = 1000m, IsEarning = false, Reason = "Verified manually"
		}, JsonOptions))
			added.StatusCode.ShouldBe(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());
		await GetPayrollPreviewAsync("2026-06", forceRefresh: true);
		await ReviewAsync(employee, "2026-06");
		using (var june = await LockAsync(employee, "2026-06"))
			june.StatusCode.ShouldBe(HttpStatusCode.OK, await june.Content.ReadAsStringAsync());

		// A full June salary brings the estimate over the limit, so the reviewed July row is out of date.
		using (var july = await LockAsync(employee, "2026-07"))
			july.StatusCode.ShouldBe(HttpStatusCode.Conflict, await july.Content.ReadAsStringAsync());
		(await IssuesAsync(employee, "2026-07")).ShouldContain("TDS_REVIEW_REQUIRED");
	}

	[PayrollWorkflowPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Returning_staff_are_checked_against_pay_and_tds_from_their_earlier_employment()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		// The new record alone pays 900000 at most, but June brings the year to about 1800000 with 150800 tax due.
		var underTaxed = await CreateSalariedEmployeeAsync("TdsFormerLow", 1000000m);
		var fullyTaxed = await CreateSalariedEmployeeAsync("TdsFormerPaid", 1000000m);
		await PayFullJuneAsync(underTaxed, 1000m);
		await PayFullJuneAsync(fullyTaxed, 200000m);
		var returnedUnderTaxed = await CreateSalariedEmployeeAsync("TdsReturnedLow", 100000m, underTaxed);
		var returnedFullyTaxed = await CreateSalariedEmployeeAsync("TdsReturnedPaid", 100000m, fullyTaxed);
		await PrepareMonthAsync(new DateOnly(2026, 7, 6), returnedUnderTaxed, returnedFullyTaxed);

		(await IssuesAsync(returnedUnderTaxed, "2026-07")).ShouldContain("TDS_REVIEW_REQUIRED");
		(await IssuesAsync(returnedFullyTaxed, "2026-07")).ShouldNotContain("TDS_REVIEW_REQUIRED");
	}

	[PayrollWorkflowPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Unpaid_months_need_no_tds_review_and_a_decision_changes_only_its_own_month()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateSalariedEmployeeAsync("TdsUnpaidMonth", 200000m);
		await CompleteMonthAsync(employee, new DateOnly(2026, 8, 3));
		var unpaid = (await GetPayrollPreviewAsync("2026-08", forceRefresh: true)).Items.Single(x => x.EmployeeId == employee);
		unpaid.TotalEarnings.ShouldBe(0m);
		unpaid.IssueCodes.ShouldNotContain("TDS_REVIEW_REQUIRED");

		await PrepareMonthAsync(new DateOnly(2026, 7, 6), employee);
		await PrepareMonthAsync(new DateOnly(2026, 6, 4), employee);
		(await IssuesAsync(employee, "2026-07")).ShouldContain("TDS_REVIEW_REQUIRED");
		var (june, july) = (await ReadMonthRevisionAsync("2026-06"), await ReadMonthRevisionAsync("2026-07"));
		(await DecideAsync(Client, employee, "2026-06", "Verified certificate")).ShouldBe(HttpStatusCode.NoContent);
		(await ReadMonthRevisionAsync("2026-06")).ShouldNotBe(june);
		(await ReadMonthRevisionAsync("2026-07")).ShouldBe(july);

		// Repeating the reason for a month that was calculated earlier clears its row without a second decision.
		(await DecideAsync(Client, employee, "2026-07", "Verified certificate")).ShouldBe(HttpStatusCode.NoContent);
		(await ReadSnapshotIssuesAsync(employee, "2026-07")).ShouldNotContain("TDS_REVIEW_REQUIRED");
		(await CountDecisionAuditsAsync(employee)).ShouldBe(1);
	}

	private async Task PayFullJuneAsync(Guid employee, decimal tds)
	{
		foreach (var day in Enumerable.Range(1, 30).Where(day => day != 4)) await SeedAttendanceOnDateAsync(employee, new DateOnly(2026, 6, day));
		await PrepareMonthAsync(new DateOnly(2026, 6, 4), employee);
		await ReviewAsync(employee, "2026-06");
		using (var added = await Client.PostAsJsonAsync($"{BaseUrl}/adjustments", new
		{
			Month = "2026-06", EmployeeId = employee, Name = "Withheld on salary", Amount = tds,
			IsEarning = false, IsManualSalaryTds = true, Reason = "Verified manually"
		}, JsonOptions))
			added.StatusCode.ShouldBe(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());
		var refreshed = await GetPayrollPreviewAsync("2026-06", forceRefresh: true);
		refreshed.Items.Single(x => x.EmployeeId == employee).DeductionComponents.Single(x => x.SemanticType == "SalaryTds")
			.Amount.ShouldBe(tds);
		await ReviewAsync(employee, "2026-06");
		using var locked = await LockAsync(employee, "2026-06");
		locked.StatusCode.ShouldBe(HttpStatusCode.OK, await locked.Content.ReadAsStringAsync());
	}

	private Task<Guid> ReadMonthRevisionAsync(string month) =>
		InSchoolAsync(services => services.GetRequiredService<IPayrollInputRevisionStore>().ReadMonthAsync(month));

	private Task<string> ReadSnapshotIssuesAsync(Guid employee, string month) => InSchoolAsync(async services =>
		(await services.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>()
			.GetAsync(x => x.EmployeeId == employee && x.MonthYear == month)).IssueCodesJson);

	private async Task<T> InSchoolAsync<T>(Func<IServiceProvider, Task<T>> read)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		return await read(scope.ServiceProvider);
	}

	private async Task<int> CountDecisionAuditsAsync(Guid employeeId)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var events = await scope.ServiceProvider.GetRequiredService<IRepository<HrAuditEvent, Guid>>()
			.GetListAsync(x => x.EntityType == "salary_tds_decision");
		return events.Count(x => x.ContextJson!.Contains(employeeId.ToString()));
	}

	private async Task<Guid> CreateSalariedEmployeeAsync(string name, decimal salary, Guid? previousEmployment = null)
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, name,
			dateOfJoining: new DateTime(2026, previousEmployment.HasValue ? 7 : 6, 1, 0, 0, 0, DateTimeKind.Utc));
		if (previousEmployment is { } previous)
			await InSchoolAsync(async services =>
			{
				var employees = services.GetRequiredService<IEmployeeRepository>();
				var returning = await employees.GetAsync(employee.Id);
				returning.LinkPreviousEmployment(previous);
				return await employees.UpdateAsync(returning, autoSave: true);
			});
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await AssignSalaryStructureAsync(employee.Id, name, earningAmount: salary, useMasterComponents: false);
		return employee.Id;
	}

	private async Task PrepareMonthAsync(DateOnly date, params Guid[] employeeIds)
	{
		foreach (var employeeId in employeeIds)
		{
			await SeedAttendanceOnDateAsync(employeeId, date);
			await CompleteMonthAsync(employeeId, date);
		}
		await GetPayrollPreviewAsync(date.ToString("yyyy-MM"), forceRefresh: true);
	}

	private async Task<List<string>> IssuesAsync(Guid employeeId, string month) =>
		(await GetPayrollPreviewAsync(month, forceRefresh: true)).Items.Single(x => x.EmployeeId == employeeId).IssueCodes;

	private async Task ReviewAsync(Guid employeeId, string month)
	{
		using var response = await Client.PostAsJsonAsync(ReviewUrl, new PayrollRunReviewRequest
		{
			Month = month, PreviewRunId = LastPreviewId(month), EmployeeIds = [employeeId]
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
	}

	private static async Task<HttpStatusCode> DecideAsync(HttpClient client, Guid employeeId, string month, string reason)
	{
		using var response = await client.PostAsJsonAsync($"{BaseUrl}/tds-decisions", new { Month = month, EmployeeId = employeeId, Reason = reason }, JsonOptions);
		return response.StatusCode;
	}
}
