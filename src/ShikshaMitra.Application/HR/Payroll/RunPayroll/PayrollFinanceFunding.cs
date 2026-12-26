using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.BankActivity;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using ShikshaMitra.TenantSettings.AcademicYears;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Funds finalized payroll from confirmed bank movements in the payroll unit of work.</summary>
public class PayrollFinanceFunding(
    IRepository<BankAccount, Guid> banks,
    IRepository<TransactionCategory, Guid> categories,
    IRepository<AcademicYear, Guid> years,
    NoneCategoryInitializer systemCategories,
    FinanceRoutingManager routing,
    ITransactionCategoryReferenceLock referenceLock,
    BankBalanceReader balances,
    ICurrentTenant tenant,
    IClock clock,
    AutomaticTransactionManager transactions,
    IRepository<Transaction, Guid> entries,
    FinanceAuditWriter audit) : ITransientDependency
{
    public async Task<List<PayrollFundingOption>> GetOptionsAsync(Guid academicYearId)
    {
        var now = new DateTimeOffset(clock.Now.ToUniversalTime());
        var accounts = await banks.GetListAsync(x => x.AcademicYearId == academicYearId &&
            x.TenantId == tenant.Id && x.IsActive &&
            (!x.EffectiveFrom.HasValue || x.EffectiveFrom <= now) &&
            (!x.EffectiveTo.HasValue || x.EffectiveTo >= now));
        var options = new List<PayrollFundingOption>();
        foreach (var bank in accounts.OrderByDescending(x => x.IsDefault).ThenBy(x => x.BankName))
        {
            var balance = await balances.ReadAsync(bank, now);
            options.Add(new(bank.Id, Label(bank), bank.IsDefault, bank.OpeningBalance,
                balance.Credits, balance.Debits, balance.AvailableBalance));
        }
        return options;
    }

    internal async Task<BankAccount> RequireFundsAsync(Guid academicYearId, Guid? bankId, decimal amount,
        string insufficientBalanceCode = "Finance:PayrollInsufficientBalance")
    {
        await referenceLock.AcquireAsync();
        var bank = await routing.RequireBankAsync(academicYearId, bankId);
        if (!bank.OpeningBalance.HasValue)
            throw new BusinessException("Finance:PayrollOpeningBalanceRequired");

        // Change a concurrency token in this transaction to fence even repeatable-read approval commands.
        bank.MarkPayrollFundingChanged();
        await banks.UpdateAsync(bank, autoSave: true);
        var balance = await balances.ReadAsync(bank, new DateTimeOffset(clock.Now.ToUniversalTime()));
        if (amount < 0 || (amount > 0 && balance.AvailableBalance < amount))
            throw new BusinessException(insufficientBalanceCode)
                .WithData("requiredAmount", amount)
                .WithData("availableBalance", balance.AvailableBalance);
        return bank;
    }

    internal async Task RecordAsync(BankAccount bank, Guid operationId, string month, decimal amount, int count)
    {
        if (amount == 0) return;
        await PostAsync(bank, operationId, $"payroll:{operationId:N}", $"Payroll {month} ({count} staff)", amount,
            "Automatic payroll expense recorded.");
    }

    /// <summary>Keeps the recorded payroll expense equal to the reissued payslip. Payslips issued without an expense are left alone.</summary>
    internal async Task RecordCorrectionAsync(SalarySlip slip, Guid correctionId, decimal difference)
    {
        if (difference == 0 || slip.PayrollExpenseId is not { } expenseId || slip.PayrollBankAccountId is not { } bankId) return;
        var bank = await banks.FindAsync(bankId) ?? throw new BusinessException(FinanceRoutingErrorCodes.InvalidBank);
        // A return must stay possible after the school stops using the account.
        if (difference > 0)
            await RequireFundsAsync(bank.AcademicYearId, bankId, difference, HRErrorCodes.PayslipCorrectionInsufficientBalance);
        else await referenceLock.AcquireAsync();
        await PostAsync(bank, expenseId, $"payroll:{expenseId:N}:correction:{correctionId:N}",
            $"Payroll {slip.MonthYear} payslip correction", difference, "Automatic payroll expense adjusted for a reissued payslip.");
    }

    private async Task PostAsync(BankAccount bank, Guid operationId, string sourceKey, string name, decimal amount, string auditSummary)
    {
        await systemCategories.InitializeAsync(await years.GetAsync(bank.AcademicYearId));
        var category = await categories.FirstOrDefaultAsync(x =>
            x.TenantId == tenant.Id && x.AcademicYearId == bank.AcademicYearId &&
            x.CategoryType == TransactionType.Expense && x.NormalizedName == "PAYROLL" &&
            x.IsActive && !x.SupersededAt.HasValue)
            ?? throw new BusinessException("Finance:PayrollCategoryMissing");
        if (await entries.AnyAsync(x => x.SourceKey == sourceKey))
            throw new BusinessException("Finance:AutomaticEntryImmutable");
        await transactions.RecordAsync(bank.AcademicYearId, category.Id, category.Name,
            bank.Id, Label(bank), name, Math.Abs(amount), 3, TransactionType.Expense,
            sourceKey, operationId, null, counterparty: "School payroll", returned: amount < 0);
        var entry = await entries.GetAsync(x => x.SourceKey == sourceKey);
        await audit.WriteAsync(bank.AcademicYearId, FinanceAuditEntityTypes.ExpenseEntry, entry.Id,
            entry.Name, FinanceAuditActions.Create, auditSummary);
    }

    private static string Label(BankAccount bank) =>
        $"{bank.BankName} • {bank.AccountNumber[^Math.Min(4, bank.AccountNumber.Length)..]}";

}
