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
using ShikshaMitra.Finance.Fees.Collections;
using Volo.Abp.Uow;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using ShikshaMitra.TenantSettings.AcademicYears;

namespace ShikshaMitra.Finance.Accounts.Payroll;

/// <summary>Funds finalized payroll from confirmed bank movements in the payroll unit of work.</summary>
public class PayrollFundingV1(
    IUnitOfWorkManager units,
    FinanceScopeAccessService scope,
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
    FinanceAuditWriter audit) : IPayrollFundingV1, ITransientDependency
{
    public async Task<IReadOnlyList<PayrollBankBalance>> GetOptionsAsync(Guid schoolId, Guid academicYearId)
    {
        EnsureSchool(schoolId);
        await scope.EnsureAcademicContextAccessibleAsync(academicYearId, null, null, null, null);
        var now = new DateTimeOffset(clock.Now.ToUniversalTime());
        var accounts = await banks.GetListAsync(x => x.AcademicYearId == academicYearId &&
            x.TenantId == tenant.Id && x.IsActive &&
            (!x.EffectiveFrom.HasValue || x.EffectiveFrom <= now) &&
            (!x.EffectiveTo.HasValue || x.EffectiveTo >= now));
        var options = new List<PayrollBankBalance>();
        var summaries = await balances.ReadManyAsync(accounts, now);
        foreach (var bank in accounts.OrderByDescending(x => x.IsDefault).ThenBy(x => x.BankName))
        {
            var balance = summaries[bank.Id];
            options.Add(new(bank.Id, Label(bank), bank.IsDefault, bank.OpeningBalance,
                balance.Credits, balance.Debits, balance.AvailableBalance));
        }
        return options;
    }

    public async Task<IAuthorizedPayrollFunding> AuthorizeAsync(Guid schoolId, Guid academicYearId, Guid? bankId, decimal maximum)
    {
        EnsureSchool(schoolId);
        var unitId = TransactionId();
        var bank = await RequireFundsAsync(academicYearId, bankId, maximum);
        return new Authorization(this, unitId, schoolId, bank, maximum);
    }

    private sealed class Authorization(PayrollFundingV1 owner, Guid unitId, Guid schoolId, BankAccount bank,
        decimal maximum) : IAuthorizedPayrollFunding
    {
        public Guid Id => bank.Id;
        private bool used;

        public Task RecordAsync(Guid operationId, string month, decimal issuedAmount, int staffCount)
        {
            owner.EnsureSchool(schoolId);
            if (owner.TransactionId() != unitId || used || operationId == Guid.Empty ||
                issuedAmount < 0 || issuedAmount > maximum || staffCount <= 0)
                throw new BusinessException("Finance:AutomaticEntryImmutable");
            used = true;
            if (issuedAmount == 0) return Task.CompletedTask;
            return owner.PostAsync(bank, operationId, $"payroll:{operationId:N}", $"Payroll {month} ({staffCount} staff)",
                issuedAmount, "Automatic payroll expense recorded.");
        }
    }

    private Guid TransactionId() => units.Current is { IsCompleted: false, Options.IsTransactional: true } current
        ? current.Id : throw new InvalidOperationException("Payroll funding requires an active transaction.");

    private void EnsureSchool(Guid schoolId)
    {
        if (schoolId == Guid.Empty || schoolId != tenant.Id)
            throw new BusinessException(FinanceRoutingErrorCodes.InvalidBank);
    }

    private async Task<BankAccount> RequireFundsAsync(Guid academicYearId, Guid? bankId, decimal amount)
    {
        await referenceLock.AcquireAsync();
        var bank = await routing.RequireBankAsync(academicYearId, bankId);
        if (!bank.OpeningBalance.HasValue)
            throw new BusinessException("Finance:PayrollOpeningBalanceRequired");

        // Change a concurrency token in this transaction to fence even repeatable-read approval commands.
        bank.MarkPayrollFundingChanged();
        await banks.UpdateAsync(bank, autoSave: true);
        var balance = await balances.ReadAsync(bank, new DateTimeOffset(clock.Now.ToUniversalTime()));
        var available = balance.AvailableBalance ?? throw new BusinessException("Finance:PayrollOpeningBalanceRequired");
        if (amount < 0 || (amount > 0 && available < amount))
            throw new BusinessException("Finance:PayrollInsufficientBalance")
                .WithData("requiredAmount", amount)
                .WithData("availableBalance", available);
        return bank;
    }

    public async Task AdjustAsync(Guid schoolId, Guid bankId, Guid expenseId, Guid correctionId, string month, decimal difference)
    {
        EnsureSchool(schoolId);
        TransactionId();
        if (difference == 0) return;
        if (expenseId == Guid.Empty || correctionId == Guid.Empty)
            throw new BusinessException("Finance:AutomaticEntryImmutable");
        var bank = await banks.FindAsync(bankId) ?? throw new BusinessException(FinanceRoutingErrorCodes.InvalidBank);
        // A return must stay possible after the school stops using the account.
        if (difference > 0)
            await RequireFundsAsync(bank.AcademicYearId, bankId, difference);
        else await referenceLock.AcquireAsync();
        await PostAsync(bank, expenseId, $"payroll:{expenseId:N}:correction:{correctionId:N}",
            $"Payroll {month} payslip correction", difference, "Automatic payroll expense adjusted for a reissued payslip.");
    }

    private async Task PostAsync(BankAccount bank, Guid operationId, string sourceKey, string name, decimal amount, string auditSummary)
    {
        await systemCategories.InitializeAsync(await years.GetAsync(bank.AcademicYearId));
        var category = await categories.FirstOrDefaultAsync(x =>
            x.TenantId == tenant.Id && x.AcademicYearId == bank.AcademicYearId &&
            x.CategoryType == TransactionType.Expense && x.NormalizedName == "PAYROLL" &&
            x.IsActive && !x.SupersededAt.HasValue)
            ?? throw new BusinessException("Finance:PayrollCategoryMissing");
        if (await entries.AnyAsync(x => x.TenantId == tenant.Id && x.SourceKey == sourceKey))
            throw new BusinessException("Finance:AutomaticEntryImmutable");
        await transactions.RecordAsync(bank.AcademicYearId, category.Id, category.Name,
            bank.Id, Label(bank), name, Math.Abs(amount), (int)PaymentMethodEnum.BankTransfer, TransactionType.Expense,
            sourceKey, operationId, null, counterparty: "School payroll", returned: amount < 0);
        var entry = await entries.GetAsync(x => x.TenantId == tenant.Id && x.SourceKey == sourceKey);
        await audit.WriteAsync(bank.AcademicYearId, FinanceAuditEntityTypes.ExpenseEntry, entry.Id,
            entry.Name, FinanceAuditActions.Create, auditSummary);
    }

    private static string Label(BankAccount bank) =>
        $"{bank.BankName} • {bank.AccountNumber[^Math.Min(4, bank.AccountNumber.Length)..]}";
}
