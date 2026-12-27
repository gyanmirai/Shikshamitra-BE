using System;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Shouldly;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll;

public partial class PayslipCorrectionAmounts_Tests
{
	[PayslipCorrectionAmountsFact]
	public async Task Historical_unlinked_payslip_cannot_change_net_pay_until_finance_reconciles_it()
	{
		var issued = await IssueAsync("LegacyFunding");
		var expenseId = Guid.Empty;
		await InTenantAsync(async services =>
		{
			var slip = await services.GetRequiredService<IRepository<SalarySlip, Guid>>().GetAsync(issued.Document.SalarySlipId);
			expenseId = slip.PayrollExpenseId!.Value;
			slip.PayrollBankAccountId.ShouldBe(issued.BankId);
		});
		await SetHistoricalLinksAsync(issued, null, null);
		var draft = await StartAsync(issued);
		var reviewed = await ReviewAsync(await CalculateAsync(draft, [Line("Exam duty", 750m, true)]));
		var apply = $"{Corrections}/{reviewed.Id}/apply";
		await AssertBlockedAsync();
		await SetHistoricalLinksAsync(issued, expenseId, null);
		await AssertBlockedAsync();
		await SetHistoricalLinksAsync(issued, null, issued.BankId);
		await AssertBlockedAsync();

		// Once both original links are restored, the same reviewed correction can post exactly once.
		await SetHistoricalLinksAsync(issued, expenseId, issued.BankId);
		var applied = await ApplyAsync(reviewed);
		(await ApplyAsync(reviewed)).ResultDocumentId.ShouldBe(applied.ResultDocumentId);
		(await PayrollExpenseAsync(issued.BankId)).ShouldBe(issued.NetPay + 750m);
		(await PayrollEntriesAsync(issued.BankId)).Count.ShouldBe(2);

		async Task AssertBlockedAsync()
		{
			await Api.PostAsJsonAsync(apply, Action(reviewed), Json)
				.ShouldRejectAsync(HRErrorCodes.PayslipCorrectionFundingReviewRequired);
			(await CurrentDocumentAsync(issued.EmployeeId)).Id.ShouldBe(issued.Document.Id);
			(await PayrollExpenseAsync(issued.BankId)).ShouldBe(issued.NetPay);
		}
	}

	[PayslipCorrectionAmountsFact]
	public async Task Historical_unlinked_payslip_can_be_reissued_when_net_pay_is_unchanged()
	{
		var issued = await IssueAsync("LegacyZero");
		await SetHistoricalLinksAsync(issued, null, null);
		var draft = await StartAsync(issued);
		var corrected = await CalculateAsync(draft, [Line("Duty payment", 250m, true), Line("Recovery", 250m, false)]);
		corrected.Candidate!.NetPay.ShouldBe(issued.NetPay);
		(await ApplyAsync(await ReviewAsync(corrected))).ResultDocumentId.ShouldNotBeNull();
		(await PayrollEntriesAsync(issued.BankId)).Count.ShouldBe(1);
	}

	// Recreate historical data on a disposable school without relaxing the issued-slip domain API.
	private Task SetHistoricalLinksAsync(IssuedPayslip issued, Guid? expenseId, Guid? bankId) =>
		InTenantAsync(async services =>
		{
			var repository = services.GetRequiredService<IRepository<SalarySlip, Guid>>();
			var slip = await repository.GetAsync(issued.Document.SalarySlipId);
			typeof(SalarySlip).GetProperty(nameof(SalarySlip.PayrollExpenseId))!.SetValue(slip, expenseId);
			typeof(SalarySlip).GetProperty(nameof(SalarySlip.PayrollBankAccountId))!.SetValue(slip, bankId);
			await repository.UpdateAsync(slip, autoSave: true);
		});
}
