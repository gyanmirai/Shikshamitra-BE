using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Accounts.CashManagement;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Accounts.Transactions;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.Finance.Accounts.Activity;

public partial class AccountsActivityAppService
{
    private sealed class DepositIncomeLine
    {
        public AccountsCashDepositIncome Link { get; init; } = null!;
        public Transaction Transaction { get; init; } = null!;
    }

    private async Task<IQueryable<DepositIncomeLine>> CashDepositIncomeAsync(
        Guid yearId, IQueryable<Transaction> recognized, IQueryable<Transaction> scoped)
    {
        var links = await evidenceQuery.CashDepositIncomeAsync(CurrentTenant.Id, yearId);
        var visible = from link in links join transaction in scoped on link.TransactionId equals transaction.Id
                      select new DepositIncomeLine { Link = link, Transaction = transaction };
        var inaccessibleBatches =
            from link in links
            join posting in recognized on link.TransactionId equals posting.Id
            where !scoped.Any(t => t.Id == posting.Id)
            select link.BatchId;
        return visible.Where(x => !inaccessibleBatches.Contains(x.Link.BatchId));
    }

    private static IQueryable<WorkspaceRecord> CashDepositRows(IQueryable<DepositIncomeLine> lines) =>
        lines.GroupBy(x => new { x.Link.BatchId, x.Link.Reference, x.Transaction.BankAccountId })
            .Select(group => new WorkspaceRecord
            {
                Id = group.Key.BatchId, SourceId = group.Key.BatchId,
                StudentId = null, FinanceFeeAccountId = null, StudentName = "",
                CategoryId = null, CategoryName = "Cash deposit",
                BankAccountId = group.Key.BankAccountId, BankLabel = group.Max(x => x.Transaction.BankLabelSnapshot) ?? "",
                Reference = group.Key.Reference, Amount = group.Sum(x => x.Transaction.Amount),
                Date = group.Min(x => x.Link.DepositDate),
                Source = "Cash deposit", Status = "Received", Counterparty = "Cash Management batch"
            });

    private async Task PopulateCashDepositDetailAsync(AccountsActivityDetailDto detail, IQueryable<Guid> accounts)
    {
        var students = await scopeAccessService.GetScopedStudentIdsQueryAsync();
        var transactions = await transactionRepository.GetQueryableAsync();
        var recognized = AccountsRecognitionQuery.ExcludeNone(transactions, await categoryRepository.GetQueryableAsync());
        var scoped = await scopeAccessService.FilterPooledCashTransactionsAsync(recognized, detail.AcademicYearId);
        scoped = scoped.Where(t => t.FinanceFeeAccountId.HasValue ? accounts.Contains(t.FinanceFeeAccountId.Value) :
            !t.StudentId.HasValue || students.Contains(t.StudentId.Value));
        var lines = (await CashDepositIncomeAsync(detail.AcademicYearId, recognized, scoped))
            .Where(x => x.Link.BatchId == detail.Id);
        var rows = await AsyncExecuter.ToListAsync(lines.Select(x => new
        {
            x.Link.Reference, x.Link.DepositDate, x.Link.DepositId, x.Link.ReceiptReference, x.Link.Payer,
            x.Transaction.BankAccountId, x.Transaction.BankLabelSnapshot, x.Transaction.Amount, x.Transaction.CategoryNameSnapshot
        }));
        if (rows.Count == 0) throw new EntityNotFoundException();

        var first = rows[0];
        detail.SourceId = detail.Id;
        detail.Reference = first.Reference;
        detail.Source = "Cash deposit";
        detail.SourceStatus = "Received";
        detail.CategoryName = "Cash deposit";
        detail.Counterparty = "Cash Management batch";
        detail.BankAccountId = first.BankAccountId;
        detail.BankLabel = first.BankLabelSnapshot ?? "";
        detail.Amount = rows.Sum(x => x.Amount);
        detail.OccurredAt = Utc(first.DepositDate);
        detail.DepositReceipts = rows.GroupBy(x => new { x.DepositId, x.ReceiptReference, x.Payer })
            .OrderBy(group => group.Key.ReceiptReference).ThenBy(group => group.Key.DepositId)
            .Select(group => new CashDepositReceiptDto(group.Key.ReceiptReference, group.Key.Payer, group.Sum(x => x.Amount))).ToList();
        detail.CategoryAmounts = rows.GroupBy(x => x.CategoryNameSnapshot ?? "Unavailable category")
            .OrderBy(group => group.Key).Select(group => new AccountsCategoryAmountDto(group.Key, group.Sum(x => x.Amount), detail.BankLabel)).ToList();
    }
}
