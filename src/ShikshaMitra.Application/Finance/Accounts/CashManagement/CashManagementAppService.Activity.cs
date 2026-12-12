using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Common;
using ShikshaMitra.Finance.Fees.Collections;
using Volo.Abp.Domain.Repositories;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Accounts_CashManagement;

namespace ShikshaMitra.Finance.Accounts.CashManagement;

public partial class CashManagementAppService
{
	private async Task<CashActivitySummary> SummarizeActivityAsync(IQueryable<CashCollection> query,
		IQueryable<Transaction>? unlinkedCashRefunds, (DateTimeOffset Start, DateTimeOffset End)? period)
	{
		var facts = await reads.SummarizeActivityAsync(query, unlinkedCashRefunds, period?.Start, period?.End);
		return new CashActivitySummary { Collected = facts.Collected, Spent = facts.Spent, Deposited = facts.Deposited };
	}

	public async Task<CashExpensePage> GetExpensesAsync(CashQuery input)
	{
		await AuthorizationService.CheckAsync(P.View);
		ValidateReadInput(input);
		var (sources, table) = await ReadFilteredSourcesAsync(await ScopedQueryAsync(input.AcademicYearId), input);
		if (input.Status.HasValue) sources = sources.Where(x => x.Status == input.Status);
		var period = await ResolveActivityPeriodAsync(input);
		var refunds = await ReadUnlinkedCashRefundsAsync(input, table, period);
		var (items, count) = await reads.ReadExpensesAsync(sources, refunds, period?.Start, period?.End,
			(input.Page - 1) * input.PageSize, input.PageSize);
		return new CashExpensePage(items.Select(item =>
			new CashExpenseRow(item.Id, item.Name, item.Amount, item.PaymentDate, item.SourceReference)).ToList(), count);
	}

	private async Task<IQueryable<Transaction>?> ReadUnlinkedCashRefundsAsync(CashQuery input, FinanceTableQuery table,
		(DateTimeOffset Start, DateTimeOffset End)? period)
	{
		// Status, search and column filters select cash receipts. An unlinked payout has no matching receipt.
		if (input.Status.HasValue || !string.IsNullOrWhiteSpace(table.Search) || table.Filters.Count > 0) return null;

		var accounts = await scope.GetScopedFeeAccountIdsQueryAsync();
		var students = await scope.GetScopedStudentIdsQueryAsync();
		var unassignedAccessible = await scope.IsAcademicContextAccessibleAsync(input.AcademicYearId, null, null, null, null);
		var query = (await transactions.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id &&
			x.AcademicYearId == input.AcademicYearId && x.TransactionType == TransactionType.Expense &&
			x.PaymentMethod == (int)PaymentMethodEnum.Cash && x.IsConfirmed && x.Amount > 0m &&
			x.CashCollectionId == null && x.BankAccountId == null && x.SourceKey != null && x.SourceKey.StartsWith("refund:") &&
			(x.FinanceFeeAccountId.HasValue ? accounts.Contains(x.FinanceFeeAccountId.Value) :
				x.StudentId.HasValue ? students.Contains(x.StudentId.Value) : unassignedAccessible && !x.EmployeeId.HasValue));
		if (period is { } interval)
		{
			var startUtc = interval.Start.UtcDateTime;
			var endUtc = interval.End.UtcDateTime;
			query = query.Where(x => x.PaymentDate >= startUtc && x.PaymentDate < endUtc);
		}
		if (input.BoardId.HasValue || input.MediumId.HasValue)
		{
			var (displayAccounts, displayStudents) = await ReadDisplayPayersAsync(input);
			query = query.Where(x => x.FinanceFeeAccountId.HasValue ? displayAccounts.Contains(x.FinanceFeeAccountId.Value) :
				x.StudentId.HasValue && displayStudents.Contains(x.StudentId.Value));
		}
		var categories = await LazyServiceProvider.LazyGetRequiredService<IRepository<TransactionCategory, Guid>>().GetQueryableAsync();
		return AccountsRecognitionQuery.ExcludeNone(query, categories);
	}
}
