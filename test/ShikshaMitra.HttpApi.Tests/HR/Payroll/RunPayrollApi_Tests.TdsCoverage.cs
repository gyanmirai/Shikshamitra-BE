using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

public partial class RunPayrollApi_Tests
{
	[PayrollWorkflowPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Unsupported_salary_or_year_needs_review_even_when_recurring_deduction_is_named_tds()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateSalariedEmployeeAsync("TdsRecurring", 600000m);
		await CreateApprovedCompensationRevisionAsync(employee, null, "Basic", 600000m, null, "TDS", 500m, null);
		await PrepareMonthAsync(new DateOnly(2026, 6, 4), employee);
		(await IssuesAsync(employee, "2026-06")).ShouldContain(IssueCodes.TdsReviewRequired);

		const string month = "2027-04";
		await PrepareMonthAsync(new DateOnly(2027, 4, 5), employee);
		var preview = await GetPayrollPreviewAsync(month, forceRefresh: true);
		var row = preview.Items.Single(x => x.EmployeeId == employee);
		row.DeductionComponents.Single(x => x.Name == "TDS").Amount.ShouldBeGreaterThan(0m);
		row.IssueCodes.ShouldContain(IssueCodes.TdsRulesUnavailable);
		(await DecideAsync(Client, employee, month, "Recurring withholding verified, no additional tax due"))
			.ShouldBe(HttpStatusCode.NoContent);
		(await IssuesAsync(employee, month)).ShouldNotContain(IssueCodes.TdsRulesUnavailable);
	}

	[PayrollWorkflowPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Unsupported_tax_year_requires_manual_tds_or_a_new_year_decision_before_issue()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateSalariedEmployeeAsync("TdsYear", 150000m);
		await PrepareMonthAsync(new DateOnly(2026, 6, 4), employee);
		(await DecideAsync(Client, employee, "2026-06", "Certificate reviewed for 2026")).ShouldBe(HttpStatusCode.NoContent);

		const string month = "2027-04";
		await PrepareMonthAsync(new DateOnly(2027, 4, 5), employee);
		(await IssuesAsync(employee, month)).ShouldContain(IssueCodes.TdsRulesUnavailable);
		await ReviewAsync(employee, month);
		using (var blocked = await LockAsync(employee, month))
		{
			var body = await blocked.Content.ReadAsStringAsync();
			blocked.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
			body.ShouldContain(HRErrorCodes.PayrollBlockingIssuesBeforeLock);
		}

		using var viewer = Factory.CreateClient();
		viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View);
		const string reason = "Reviewed 2027 salary certificate and prior withholding";
		(await DecideAsync(viewer, employee, month, reason)).ShouldBe(HttpStatusCode.Forbidden);
		(await DecideAsync(Client, employee, month, " ")).ShouldBe(HttpStatusCode.BadRequest);
		(await DecideAsync(Client, employee, month, reason)).ShouldBe(HttpStatusCode.NoContent);
		(await DecideAsync(Client, employee, month, reason)).ShouldBe(HttpStatusCode.NoContent);
		(await CountDecisionAuditsAsync(employee)).ShouldBe(2);
		(await IssuesAsync(employee, month)).ShouldNotContain(IssueCodes.TdsRulesUnavailable);
		await ReviewAsync(employee, month);
		using var issued = await LockAsync(employee, month);
		issued.StatusCode.ShouldBe(HttpStatusCode.OK, await issued.Content.ReadAsStringAsync());
	}

	[PayrollWorkflowPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Unsupported_tax_year_accepts_reviewed_manual_tds_and_preserves_lock_replay()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await CreateSalariedEmployeeAsync("TdsManual", 100000m);
		const string month = "2027-04";
		await PrepareMonthAsync(new DateOnly(2027, 4, 5), employee);
		(await IssuesAsync(employee, month)).ShouldContain(IssueCodes.TdsRulesUnavailable);
		await ReviewAsync(employee, month);
		using var labelOnly = await Client.PostAsJsonAsync($"{BaseUrl}/adjustments", new
		{
			Month = month, EmployeeId = employee, Name = "TDS", Amount = 500m, IsEarning = false, Reason = "Name only"
		}, JsonOptions);
		labelOnly.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var added = await Client.PostAsJsonAsync($"{BaseUrl}/adjustments", new
		{
			Month = month, EmployeeId = employee, Name = "Withheld", Amount = 500m,
			IsManualSalaryTds = true, IsEarning = false, Reason = "Reviewed manually for 2027"
		}, JsonOptions);
		added.StatusCode.ShouldBe(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());
		(await added.Content.ReadFromJsonAsync<PayrollAdjustmentDto>(JsonOptions))!.SourceType.ShouldBe("MANUAL_SALARY_TDS");
		(await IssuesAsync(employee, month)).ShouldNotContain(IssueCodes.TdsRulesUnavailable);
		await ReviewAsync(employee, month);
		var request = await CreateFundedLockAsync(employee, month);
		using var finalizer = CreateClientAs(FinalizerId);
		using var issued = await finalizer.PostAsJsonAsync(BaseUrl, request, JsonOptions);
		issued.StatusCode.ShouldBe(HttpStatusCode.OK, await issued.Content.ReadAsStringAsync());
		using var replay = await finalizer.PostAsJsonAsync(BaseUrl, request, JsonOptions);
		replay.StatusCode.ShouldBe(HttpStatusCode.OK, await replay.Content.ReadAsStringAsync());
		(await CountDecisionAuditsAsync(employee)).ShouldBe(0);
	}
}
