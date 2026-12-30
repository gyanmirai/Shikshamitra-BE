using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShikshaMitra.Finance.Accounts.Payroll;

/// <summary>School-scoped payroll integration. All writes join the caller's transaction.</summary>
public interface IPayrollFundingV1
{
    Task<IReadOnlyList<PayrollBankBalance>> GetOptionsAsync(Guid schoolId, Guid academicYearId);
    Task<IAuthorizedPayrollFunding> AuthorizeAsync(Guid schoolId, Guid academicYearId, Guid? bankId, decimal maximum);
    Task AdjustAsync(Guid schoolId, Guid bankId, Guid expenseId, Guid correctionId, string month, decimal difference);
}

public sealed record PayrollBankBalance(Guid Id, string Label, bool IsDefault, decimal? OpeningBalance,
    decimal Credits, decimal Debits, decimal? AvailableBalance);

/// <summary>Valid only inside the authorizing transaction. Direct issuance may post a smaller approved subset.</summary>
public interface IAuthorizedPayrollFunding
{
    Guid Id { get; }
    Task RecordAsync(Guid operationId, string month, decimal issuedAmount, int staffCount);
}
