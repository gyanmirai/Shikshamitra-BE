using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public partial class PayslipCorrectionAmounts_Tests
{
	[PayslipCorrectionAmountsFact]
	public async Task Unpaid_payslip_accepts_every_one_off_change_and_keeps_the_expense_equal()
	{
		var issued = await IssueAsync("UnpaidLines", lines: [("Festival bonus", 1000m, true), ("Damage recovery", 400m, false)]);

		// Increase the earning, reduce the deduction and add one of each.
		var draft = await StartAsync(issued);
		draft.OriginalAdjustments.Select(x => x.Name).Order().ShouldBe(["Damage recovery", "Festival bonus"]);
		var lines = Editable(draft);
		lines.Single(x => x.IsEarning).Amount = 1500m;
		lines.Single(x => !x.IsEarning).Amount = 100m;
		lines.Add(Line("Exam duty", 250m, true));
		lines.Add(Line("Advance recovery", 50m, false));
		var reviewed = await ReviewAsync(await CalculateAsync(draft, lines));
		var applied = await ApplyAsync(reviewed);
		applied.Candidate!.NetPay.ShouldBe(issued.NetPay + 500m + 300m + 250m - 50m);
		applied.OriginalAdjustments.Single(x => x.IsEarning).Amount.ShouldBe(1000m);
		(await PayrollExpenseAsync(issued.BankId)).ShouldBe(applied.Candidate.NetPay);

		// The retry returns the same payslip and records nothing twice.
		(await ApplyAsync(reviewed)).ResultDocumentId.ShouldBe(applied.ResultDocumentId);
		(await PayrollEntriesAsync(issued.BankId)).Count.ShouldBe(2);

		// Changing only attendance later keeps the corrected amounts.
		var second = await StartAsync(issued);
		second.OriginalNetPay.ShouldBe(applied.Candidate.NetPay);
		second.Adjustments.Count.ShouldBe(4);
		second.Attendance.First(IsPresentWeekday).Status = EmployeeAttendanceStatusType.FullDayLeave;
		var attendanceOnly = await ApplyAsync(await ReviewAsync(await CalculateAsync(second)));
		attendanceOnly.Candidate!.PayrollAdjustments.Sum(x => x.IsEarning ? x.Amount : -x.Amount).ShouldBe(1500m + 250m - 100m - 50m);
		attendanceOnly.Candidate.NetPay.ShouldBeLessThan(applied.Candidate.NetPay);

		// Removing every line returns money to the account that paid the payroll.
		var third = await ApplyAsync(await ReviewAsync(await CalculateAsync(await StartAsync(issued), [])));
		third.Candidate!.PayrollAdjustments.ShouldBeEmpty();
		var entries = await PayrollEntriesAsync(issued.BankId);
		entries.Sum(x => x.Amount).ShouldBe(third.Candidate.NetPay);
		entries.Count.ShouldBe(4);
		entries.ShouldContain(x => x.Amount < 0m);
		entries.Select(x => x.SourceId).Distinct().ShouldHaveSingleItem();

		// The month's recorded adjustments stay as they were issued.
		await InTenantAsync(async services =>
		{
			var rows = await services.GetRequiredService<IRepository<PayrollAdjustment, Guid>>().GetListAsync(x => x.EmployeeId == issued.EmployeeId);
			rows.Select(x => x.Amount).Order().ShouldBe([400m, 1000m]);
		});
	}

	[PayslipCorrectionAmountsFact]
	public async Task Reissue_needs_enough_balance_in_the_account_that_paid()
	{
		var issued = await IssueAsync("ShortBalance", openingBalance: 30000m);
		var reviewed = await ReviewAsync(await CalculateAsync(await StartAsync(issued), [Line("Arrears", 5000m, true)]));
		await Api.PostAsJsonAsync($"{Corrections}/{reviewed.Id}/apply", Action(reviewed), Json)
			.ShouldRejectAsync(HRErrorCodes.PayslipCorrectionInsufficientBalance);
		(await PayrollExpenseAsync(issued.BankId)).ShouldBe(issued.NetPay);
		(await CurrentDocumentAsync(issued.EmployeeId)).Id.ShouldBe(issued.Document.Id);
	}

	[PayslipCorrectionAmountsFact]
	public async Task Esi_is_recalculated_and_an_unclassified_earning_blocks_review()
	{
		var issued = await IssueAsync("EsiLines", salary: 10000m, esi: true);
		var draft = await StartAsync(issued);
		var custom = await CalculateAsync(draft, [Line("Custom earning", 1000m, true)]);
		custom.Candidate!.IssueCodes.ShouldContain("ESI_WAGE_CLASSIFICATION_REQUIRED");
		(await Api.PostAsJsonAsync($"{Corrections}/{custom.Id}/review", Action(custom), Json)).IsSuccessStatusCode.ShouldBeFalse();

		var option = (await Api.GetFromJsonAsync<PayrollAdjustmentEarningOption[]>("/api/payroll/run/adjustments/earning-options", Json))![0];
		var line = Line(option.Name, 1000m, true);
		line.EarningComponentId = option.Id;
		var calculated = await CalculateAsync(custom, [line]);
		var esiBefore = calculated.OriginalEmployerCost - calculated.OriginalEarnings;
		(calculated.Candidate!.EmployerCost - calculated.Candidate.TotalEarnings).ShouldBeGreaterThan(esiBefore);
		calculated.Candidate.NetPay.ShouldBeLessThan(issued.NetPay + 1000m);
		var applied = await ApplyAsync(await ReviewAsync(calculated));
		(await PayrollExpenseAsync(issued.BankId)).ShouldBe(applied.Candidate!.NetPay);
	}

	[PayslipCorrectionAmountsFact]
	public async Task Increasing_unpaid_earnings_reopens_a_tax_decision_while_unchanged_earnings_keep_it()
	{
		var issued = await IssueAsync("TdsCeiling", openingBalance: 3000000m, recordNoTds: true,
			lines: [("Synthetic arrears", 1300000m, true)]);
		var draft = await StartAsync(issued);
		var unchanged = await CalculateAsync(draft);
		unchanged.Candidate!.IssueCodes.Intersect(Statutory.SalaryTdsReview.DecisionIssues).ShouldBeEmpty();

		var lines = Editable(unchanged);
		lines.Single(x => x.IsEarning).Amount += 50000m;
		var increased = await CalculateAsync(unchanged, lines);
		increased.Candidate!.TotalEarnings.ShouldBe(increased.OriginalEarnings + 50000m);
		increased.Candidate.IssueCodes.Intersect(Statutory.SalaryTdsReview.DecisionIssues).ShouldHaveSingleItem();
		await Api.PostAsJsonAsync($"{Corrections}/{increased.Id}/review", Action(increased), Json)
			.ShouldRejectAsync(HRErrorCodes.PayrollBlockingIssuesBeforeLock, HttpStatusCode.BadRequest);
		(await PayrollExpenseAsync(issued.BankId)).ShouldBe(issued.NetPay);

		var corrected = await CalculateAsync(increased, [.. lines, Line("TDS", 10000m, false)]);
		corrected.Candidate!.IssueCodes.Intersect(Statutory.SalaryTdsReview.DecisionIssues).ShouldBeEmpty();
		var applied = await ApplyAsync(await ReviewAsync(corrected));
		applied.Candidate!.NetPay.ShouldBe(issued.NetPay + 40000m);
	}

	[PayslipCorrectionAmountsFact]
	public async Task Unpaid_tds_can_change_but_removing_due_tds_needs_a_decision()
	{
		// The staff member joined this month, so the salary is high enough to be taxable for the months left in the tax year.
		var issued = await IssueAsync("UnpaidTds", salary: 400000m, lines: [("TDS", 5000m, false)]);
		var draft = await StartAsync(issued);
		var lines = Editable(draft);
		await TryCalculateAsync(draft, [.. lines, Line("Income Tax", 100m, false)]).ShouldRejectAsync(HRErrorCodes.SalaryTdsReviewRequired);

		var removed = await CalculateAsync(draft, []);
		// The yearly check covers tax year 2026-27.
		if (Statutory.SalaryTdsReview.TaxYear(Month.Year, Month.Month) == 2026 && Month.Month != 3)
		{
			removed.Candidate!.IssueCodes.ShouldContain("TDS_REVIEW_REQUIRED");
			(await Api.PostAsJsonAsync($"{Corrections}/{removed.Id}/review", Action(removed), Json)).IsSuccessStatusCode.ShouldBeFalse();
		}

		// The draft now has no lines, so the replacement is a new one.
		var replacement = Line("TDS", 7000m, false);
		replacement.Name = "Reviewed withholding";
		var changed = await CalculateAsync(removed, [replacement]);
		changed.Candidate!.NetPay.ShouldBe(issued.NetPay - 2000m);
		changed.Candidate.DeductionComponents.Single(x => x.Name == replacement.Name).SemanticType.ShouldBe("SalaryTds");
		var applied = await ApplyAsync(await ReviewAsync(changed));
		(await PayrollExpenseAsync(issued.BankId)).ShouldBe(applied.Candidate!.NetPay);
		(await StartAsync(issued)).OriginalAdjustments.Single(x => x.Name == replacement.Name).SourceType.ShouldBe("MANUAL_SALARY_TDS");
	}

	[PayslipCorrectionAmountsFact]
	public async Task Paid_payslip_settles_arrears_and_refunds_but_refuses_new_deductions_and_tds()
	{
		var issued = await IssueAsync("PaidLines", salary: 60000m,
			lines: [("Festival bonus", 1000m, true), ("Damage recovery", 400m, false), ("TDS", 500m, false)]);

		await PayAsync(issued);
		var later = Month.AddMonths(1);
		await workflow.SeedAttendanceAsync(issued.EmployeeId, later);
		var target = await workflow.CalculateAsync(later);

		var draft = await StartAsync(issued);
		await RefusedAsync(HRErrorCodes.PayslipCorrectionPaidDeduction, lines => lines.Add(Line("Advance recovery", 50m, false)));
		await RefusedAsync(HRErrorCodes.PayslipCorrectionPaidDeduction, lines => lines.Single(x => x.Name == "Damage recovery").Amount = 401m);
		await RefusedAsync(HRErrorCodes.PayslipCorrectionPaidDeduction, lines => lines.Single(x => x.Name == "Damage recovery").Name = "Renamed recovery");
		await RefusedAsync(HRErrorCodes.PayslipCorrectionPaidDeduction, lines => lines.Single(x => x.IsEarning).IsEarning = false);
		await RefusedAsync(HRErrorCodes.PayslipCorrectionPaidTds, lines => lines.Single(x => x.Name == "TDS").Amount = 600m);
		await RefusedAsync(HRErrorCodes.PayslipCorrectionPaidTds, lines => lines.RemoveAll(x => x.Name == "TDS"));

		var allowed = Editable(draft);
		allowed.Single(x => x.IsEarning).Amount = 1800m;
		allowed.RemoveAll(x => x.Name == "Damage recovery");
		var before = await workflow.EmployeeAsync(target.Id, issued.EmployeeId);
		var reviewed = await ReviewAsync(await CalculateAsync(draft, allowed));
		reviewed.Candidate!.NetPay.ShouldBe(issued.NetPay + 1200m);
		await SendAsync($"{Corrections}/{reviewed.Id}/settle", Settlement(reviewed, later, target.Id));
		var after = await workflow.EmployeeAsync((await workflow.CalculateAsync(later)).Id, issued.EmployeeId);
		(after.NetPay - before.NetPay).ShouldBe(1200m);
		// The later payroll records this money, so the original expense does not change.
		(await PayrollExpenseAsync(issued.BankId)).ShouldBe(issued.NetPay);

		// A later correction starts from the settled amounts, and can recover an overpaid earning.
		var followup = await StartAsync(issued);
		followup.OriginalAdjustments.Select(x => (x.Name, x.Amount)).Order().ShouldBe([("Festival bonus", 1800m), ("TDS", 500m)]);
		var recovery = Editable(followup);
		recovery.RemoveAll(x => x.IsEarning);
		(await CalculateAsync(followup, recovery)).Candidate!.NetPay.ShouldBe(issued.NetPay + 1200m - 1800m);

		async Task RefusedAsync(string code, System.Action<List<PayslipCorrectionLineDto>> change)
		{
			var lines = Editable(draft);
			change(lines);
			await TryCalculateAsync(draft, lines).ShouldRejectAsync(code);
		}
	}

	[PayslipCorrectionAmountsFact]
	public async Task Lines_from_other_sources_and_people_without_access_cannot_change_amounts()
	{
		var issued = await IssueAsync("GuardedLines", lines: [("Festival bonus", 1000m, true)]);
		var draft = await StartAsync(issued);
		var unknown = Editable(draft);
		unknown[0].Id = Guid.NewGuid();
		await TryCalculateAsync(draft, unknown).ShouldRejectAsync(HRErrorCodes.PayslipConflict);
		await TryCalculateAsync(draft, [.. Editable(draft), .. Editable(draft)]).ShouldRejectAsync(HRErrorCodes.PayslipConflict);
		(await TryCalculateAsync(draft, [Line("Zero", 0m, true)])).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await TryCalculateAsync(draft, [Line("Fraction", 1.005m, true)])).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await TryCalculateAsync(draft, [Line(" ", 1m, true)])).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var invalidComponent = Line("Unknown component", 10m, true);
		invalidComponent.EarningComponentId = Guid.NewGuid();
		(await TryCalculateAsync(draft, [invalidComponent])).IsSuccessStatusCode.ShouldBeFalse();

		var url = $"{Corrections}/{draft.Id}/calculate";
		var body = Calculation(draft, [Line("Denied", 10m, true)]);
		using var denied = factory.CreateClient();
		denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "__none__");
		(await denied.PostAsJsonAsync(url, body, Json)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var otherSchool = await factory.CreateOtherSchoolAdminAsync();
		await otherSchool.PostAsJsonAsync(url, body, Json).ShouldDenyWithoutDataAsync("concurrencyStamp");
		(await Api.GetFromJsonAsync<PayslipCorrectionDto[]>($"{Corrections}?documentId={issued.Document.Id}", Json))!
			.Single(x => x.Id == draft.Id).ConcurrencyStamp.ShouldBe(draft.ConcurrencyStamp);
	}

	[PayslipCorrectionAmountsFact]
	public async Task Payment_and_reissue_at_the_same_time_leave_one_consistent_result()
	{
		var issued = await IssueAsync("PaymentRace");
		var reviewed = await ReviewAsync(await CalculateAsync(await StartAsync(issued), [Line("Arrears", 700m, true)]));
		var url = $"{Corrections}/{reviewed.Id}/apply";
		var results = await Task.WhenAll(Api.PostAsJsonAsync(url, Action(reviewed), Json),
			Api.PostAsJsonAsync(url, Action(reviewed), Json), PaymentAsync(issued));
		results.ShouldNotContain(x => (int) x.StatusCode >= 500);
		results[0].IsSuccessStatusCode.ShouldBe(results[1].IsSuccessStatusCode);
		// Payment names one document, so only one of the two outcomes can win.
		results[2].IsSuccessStatusCode.ShouldBe(!results[0].IsSuccessStatusCode);
		var entries = await PayrollEntriesAsync(issued.BankId);
		entries.Count.ShouldBe(results[0].IsSuccessStatusCode ? 2 : 1);
		entries.Sum(x => x.Amount).ShouldBe(issued.NetPay + (results[0].IsSuccessStatusCode ? 700m : 0m));
	}

	private static SettlePayslipCorrectionDto Settlement(PayslipCorrectionDto correction, DateTime month, Guid previewRunId) => new()
	{ ConcurrencyStamp = correction.ConcurrencyStamp, TargetMonth = month.ToString("yyyy-MM"), PreviewRunId = previewRunId };
}
