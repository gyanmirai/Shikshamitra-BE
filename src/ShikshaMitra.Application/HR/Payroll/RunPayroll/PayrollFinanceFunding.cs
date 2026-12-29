using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Accounts.Payroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Maps the HR public contract and historical payslip links to Finance.</summary>
public class PayrollFinanceFunding(IPayrollFundingV1 finance, ICurrentTenant tenant) : ITransientDependency
{
    public async Task<List<PayrollFundingOption>> GetOptionsAsync(Guid academicYearId)
    {
        var options = await finance.GetOptionsAsync(tenant.GetId(), academicYearId);
        return options.Select(x => new PayrollFundingOption(x.Id, x.Label, x.IsDefault, x.OpeningBalance,
            x.Credits, x.Debits, x.AvailableBalance)).ToList();
    }

    internal Task<IAuthorizedPayrollFunding> RequireFundsAsync(Guid academicYearId, Guid? bankId, decimal amount) =>
        finance.AuthorizeAsync(tenant.GetId(), academicYearId, bankId, amount);

    internal async Task RecordCorrectionAsync(SalarySlip slip, Guid correctionId, decimal difference)
    {
        if (difference == 0m) return;
        if (slip.PayrollExpenseId is not { } expenseId || expenseId == Guid.Empty ||
            slip.PayrollBankAccountId is not { } bankId || bankId == Guid.Empty)
            throw new BusinessException(HRErrorCodes.PayslipCorrectionFundingReviewRequired);
        try
        {
            await finance.AdjustAsync(tenant.GetId(), bankId, expenseId, correctionId, slip.MonthYear, difference);
        }
        catch (BusinessException error) when (error.Code == "Finance:PayrollInsufficientBalance")
        {
            throw new BusinessException(HRErrorCodes.PayslipCorrectionInsufficientBalance, innerException: error)
                .WithData("requiredAmount", difference)
                .WithData("availableBalance", error.Data["availableBalance"]!);
        }
    }
}
