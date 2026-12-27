using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using static ShikshaMitra.HR.Payroll.EsiPayrollWorkflowScenario;

namespace ShikshaMitra.HR.Payroll;

public partial class PayrollCloseReconciliation_Tests
{
	private static async Task ReconcileAsync(PayslipPostgresTestFactory factory, HttpClient api, DateTime month,
		PayslipDocumentDto document, Guid bankId, decimal expectedNet, bool confirm)
	{
		async Task<SalaryPaymentRowDto> ReadPaymentAsync()
		{
			var url = $"/api/payroll/salary-payments?monthYear={month:yyyy-MM}";
			var rows = await api.GetFromJsonAsync<SalaryPaymentMonthDto>(url);
			var row = rows!.Items.Single(x => x.DocumentId == document.Id);
			row.NetPay.ShouldBe(expectedNet);
			return row;
		}

		(await ReadPaymentAsync()).IsPaid.ShouldBeFalse();
		if (confirm)
		{
			var request = new RecordPayslipPaymentDto
			{
				DocumentId = document.Id, IdempotencyKey = Guid.NewGuid(),
				PaidAt = DateTimeOffset.UtcNow.AddMinutes(-1), Reference = "Synthetic confirmation"
			};
			for (var attempt = 0; attempt < 2; attempt++)
			{
				using var response = await api.PostAsJsonAsync("/api/payroll/payslip-documents/payment", request);
				await RequireSuccess(response);
			}
		}
		(await ReadPaymentAsync()).IsPaid.ShouldBe(confirm);

		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Tenant);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var slip = await services.GetRequiredService<IRepository<SalarySlip, Guid>>().GetAsync(document.SalarySlipId);
		slip.PayrollBankAccountId.ShouldBe(bankId);
		slip.PayrollExpenseId.ShouldNotBeNull();
		var movements = await services.GetRequiredService<IRepository<Transaction, Guid>>()
			.GetListAsync(x => x.BankAccountId == bankId);
		var expense = movements.ShouldHaveSingleItem();
		expense.TenantId.ShouldBe(Tenant);
		expense.SourceKey.ShouldBe($"payroll:{slip.PayrollExpenseId:N}");
		expense.TransactionType.ShouldBe(TransactionType.Expense);
		expense.Amount.ShouldBe(expectedNet);
		await unit.CompleteAsync();

		var balances = await api.GetFromJsonAsync<PayrollFundingOption[]>(
			$"/api/payroll/run/funding-options?academicYearId={expense.AcademicYearId}");
		var bank = balances!.Single(x => x.Id == bankId);
		bank.Debits.ShouldBe(expectedNet);
		bank.AvailableBalance.ShouldBe(1_000_000m - expectedNet);
	}
}
