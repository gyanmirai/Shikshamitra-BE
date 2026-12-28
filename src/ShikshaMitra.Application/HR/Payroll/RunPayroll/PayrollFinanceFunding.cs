using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Accounts;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Maps scoped payroll commands to Finance in the caller's unit of work.</summary>
public sealed class PayrollFinanceFunding(PayrollFundingService finance) : ITransientDependency
{
    public async Task<List<PayrollFundingOption>> GetOptionsAsync(Guid academicYearId) =>
        (await finance.GetOptionsAsync(academicYearId)).Select(bank => new PayrollFundingOption(
            bank.Id, bank.Name, bank.IsDefault, bank.OpeningBalance, bank.Credits, bank.Debits, bank.AvailableBalance)).ToList();

    internal Task<PayrollFundingAccount> RequireFundsAsync(Guid academicYearId, Guid? bankId, decimal amount) =>
        finance.RequireFundsAsync(academicYearId, bankId, amount);

    internal Task RecordAsync(PayrollFundingAccount account, Guid operationId, string month, decimal amount, int count) =>
        finance.RecordAsync(account, operationId, month, amount, count);

    internal Task RecordCorrectionAsync(SalarySlip slip, Guid correctionId, decimal difference) =>
        difference == 0 || slip.PayrollExpenseId is not { } expenseId || slip.PayrollBankAccountId is not { } bankId
            ? Task.CompletedTask
            : finance.RecordCorrectionAsync(expenseId, bankId, slip.MonthYear, correctionId, difference,
                HRErrorCodes.PayslipCorrectionInsufficientBalance);
}
