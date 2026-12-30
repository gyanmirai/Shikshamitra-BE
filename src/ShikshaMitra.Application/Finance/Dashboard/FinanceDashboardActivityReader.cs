using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Dashboard;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Dashboard;

[RemoteService(false)]
public class FinanceDashboardActivityReader(FinanceDashboardPayerScope payerScope, FinanceScopeAccessService financeScope,
    IReadOnlyRepository<FeePaymentReceipt, Guid> receipts, IReadOnlyRepository<FeeRecordMetadata, Guid> collections,
    IReadOnlyRepository<PaymentMethodRecord, Guid> paymentRecords,
    IReadOnlyRepository<Transaction, Guid> transactions, IReadOnlyRepository<TransactionCategory, Guid> categories)
    : ApplicationService
{
    internal async Task<FinanceDashboardActivityDto> ReadAsync(Guid yearId, DateOnly from, DateOnly to,
        bool canReadCollections, bool canReadIncome, bool canReadExpenses, bool yearWide,
        CancellationToken cancellationToken, FinanceDashboardFilter? filter = null)
    {
        if (!canReadCollections && !canReadIncome && !canReadExpenses)
            return new(null, null, [], null, null, null, null, []);

        var scope = await payerScope.ReadAsync(yearId, cancellationToken);
        var students = scope.Placements.Select(row => row.StudentId);
        var accounts = scope.Accounts.Select(row => row.Id);

        decimal? confirmedFees = null;
        int? receiptCount = null;
        int? pendingVerificationCount = null;
        decimal? pendingVerificationAmount = null;
        string? unavailable = null;
        var days = new List<FinanceDashboardDayDto>();
        IReadOnlyList<FinanceDashboardPaymentMethodDto> paymentMethods = [];
        if (canReadCollections)
        {
            var selected = await payerScope.FilterAsync(scope, yearId, filter);
            var selectedStudents = selected.Placements.Select(row => row.StudentId);
            var selectedAccounts = selected.Accounts.Select(row => row.Id);
            var pendingReceipts = (await receipts.GetQueryableAsync()).Where(row =>
                row.TenantId == CurrentTenant.Id && row.AcademicYearId == yearId && row.ReceiptDate >= from && row.ReceiptDate <= to &&
                row.ReceiptKind == FeeReceiptKind.ProvisionalFee && row.VerificationStatus == FeeReceiptVerificationStatus.PendingVerification &&
                row.LinkedFinalReceiptId == null &&
                (row.FinanceFeeAccountId.HasValue ? selectedAccounts.Contains(row.FinanceFeeAccountId.Value) :
                    row.StudentId.HasValue && selectedStudents.Contains(row.StudentId.Value)));
            var pendingSummary = await AsyncExecuter.ToListAsync(pendingReceipts.GroupBy(_ => 1).Select(group => new
                { Count = group.Count(), Amount = group.Sum(row => row.TotalPaidAmount) }), cancellationToken);
            pendingVerificationCount = pendingSummary.SingleOrDefault()?.Count ?? 0;
            pendingVerificationAmount = pendingSummary.SingleOrDefault()?.Amount ?? 0m;
            var validCollections = (await collections.GetQueryableAsync())
                .Where(DashboardCollectionEvidence.ConfirmedTransaction)
                .Where(row => row.TenantId == CurrentTenant.Id && row.AcademicYearId == yearId);
            var confirmedReceipts = (await receipts.GetQueryableAsync())
                .Where(DashboardCollectionEvidence.ConfirmedReceipt)
                .Where(row => row.TenantId == CurrentTenant.Id && row.AcademicYearId == yearId &&
                    row.ReceiptDate >= from && row.ReceiptDate <= to &&
                    validCollections.Any(collection => collection.Id == row.FeeCollectionTransactionId &&
                        collection.StudentId == row.StudentId && collection.FinanceFeeAccountId == row.FinanceFeeAccountId) &&
                    (row.FinanceFeeAccountId.HasValue ? selectedAccounts.Contains(row.FinanceFeeAccountId.Value) :
                        row.StudentId.HasValue && selectedStudents.Contains(row.StudentId.Value)));
            var rows = await AsyncExecuter.ToListAsync(confirmedReceipts
                .Select(row => new { row.Id, row.FeeCollectionTransactionId, row.ReceiptDate, row.TotalPaidAmount, row.ReceiptScope, row.ExtraProperties }),
                cancellationToken);
            if (rows.Count > 0)
            {
                var receiptCollectionIds = rows.Select(row => row.FeeCollectionTransactionId).Distinct().ToArray();
                paymentMethods = await AsyncExecuter.ToListAsync((await paymentRecords.GetQueryableAsync())
                    .Where(payment => payment.TenantId == CurrentTenant.Id &&
                        Enumerable.Contains(receiptCollectionIds, payment.FeeRecordMetadataId))
                    .GroupBy(payment => payment.PaymentMethod)
                    .Select(group => new FinanceDashboardPaymentMethodDto(group.Key, group.Sum(payment => payment.Amount))),
                    cancellationToken);
            }
            var amountKey = nameof(FeePaymentReceipt.FeePaidAmount);
            if (rows.Any(row => row.ReceiptScope == FeeReceiptScope.Combined && !row.ExtraProperties.ContainsKey(amountKey)))
            {
                unavailable = "Some older receipts lack a fee breakdown. Choose a shorter period or review them in Finance.";
            }
            else
            {
                days = rows.GroupBy(row => row.ReceiptDate)
                    .OrderBy(group => group.Key).Select(group => new FinanceDashboardDayDto(group.Key,
                        group.Sum(row =>
                        {
                            var receipt = new FeePaymentReceipt(row.Id)
                                { ReceiptScope = row.ReceiptScope, TotalPaidAmount = row.TotalPaidAmount };
                            if (row.ExtraProperties.TryGetValue(amountKey, out var value)) receipt.ExtraProperties[amountKey] = value;
                            return receipt.FeePaidAmount;
                        }))).ToList();
                confirmedFees = days.Sum(row => row.Amount);
                receiptCount = rows.Count;
            }
        }

        decimal? income = null;
        decimal? expenses = null;
        int? accountEntryCount = null;
        IReadOnlyList<FinanceDashboardAccountMonthDto>? accountMonths = null;
        IReadOnlyList<FinanceDashboardAccountCategoryDto>? accountCategories = null;
        if (canReadIncome || canReadExpenses)
        {
            var (start, end) = AccountsRegisterPeriod.Resolve(from.ToDateTime(TimeOnly.MinValue),
                to.ToDateTime(TimeOnly.MinValue), null, null);
            var periodTransactions = (await transactions.GetQueryableAsync()).Where(entry =>
                entry.PaymentDate >= start && entry.PaymentDate < end && entry.IsConfirmed &&
                (canReadIncome && entry.TransactionType == TransactionType.Income ||
                 canReadExpenses && entry.TransactionType == TransactionType.Expense) &&
                (entry.FinanceFeeAccountId.HasValue ? accounts.Contains(entry.FinanceFeeAccountId.Value) :
                    entry.StudentId.HasValue ? students.Contains(entry.StudentId.Value) : yearWide));
            var scoped = await financeScope.FilterPooledCashTransactionsAsync(periodTransactions, yearId);
            var categoryQuery = (await categories.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id);
            var recognized = from entry in AccountsRecognitionQuery.ExcludeNone(scoped, categoryQuery)
                join category in categoryQuery on entry.CategoryId equals category.Id
                select new { entry.TransactionType, entry.PaymentDate, entry.Amount, Category = category.Name };
            var totals = await AsyncExecuter.ToListAsync(recognized
                .GroupBy(entry => new { entry.TransactionType, Year = entry.PaymentDate.AddMinutes(330).Year, Month = entry.PaymentDate.AddMinutes(330).Month, entry.Category })
                .Select(group => new { Type = group.Key.TransactionType, group.Key.Year, group.Key.Month, group.Key.Category, Amount = group.Sum(entry => entry.Amount), Count = group.Count() }),
                cancellationToken);
            if (canReadIncome) income = totals.Where(row => row.Type == TransactionType.Income).Sum(row => row.Amount);
            if (canReadExpenses) expenses = totals.Where(row => row.Type == TransactionType.Expense).Sum(row => row.Amount);
            accountEntryCount = totals.Sum(row => row.Count);
            accountMonths = totals.GroupBy(row => new { row.Year, row.Month }).OrderBy(group => group.Key.Year).ThenBy(group => group.Key.Month)
                .Select(group => new FinanceDashboardAccountMonthDto(group.Key.Year, group.Key.Month,
                    canReadIncome ? group.Where(row => row.Type == TransactionType.Income).Sum(row => row.Amount) : null,
                    canReadExpenses ? group.Where(row => row.Type == TransactionType.Expense).Sum(row => row.Amount) : null)).ToArray();
            accountCategories = totals.GroupBy(row => row.Category).OrderBy(group => group.Key)
                .Select(group => new FinanceDashboardAccountCategoryDto(group.Key,
                    canReadIncome && group.Any(row => row.Type == TransactionType.Income) ? group.Where(row => row.Type == TransactionType.Income).Sum(row => row.Amount) : null,
                    canReadExpenses && group.Any(row => row.Type == TransactionType.Expense) ? group.Where(row => row.Type == TransactionType.Expense).Sum(row => row.Amount) : null)).ToArray();
        }

        return new(confirmedFees, receiptCount, days, income, expenses, accountEntryCount, unavailable, paymentMethods)
        {
            PendingVerificationCount = pendingVerificationCount,
            PendingVerificationAmount = pendingVerificationAmount,
            AccountMonths = accountMonths,
            AccountCategories = accountCategories
        };
    }
}
