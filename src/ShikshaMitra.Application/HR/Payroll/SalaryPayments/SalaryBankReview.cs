using System;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.Data;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

internal static class SalaryBankReview
{
	private const string IssuedDestination = "IssuedBankRevisionV1";

	internal static void Capture(PayslipDocument document, EmployeePayrollDetails? details, ISalaryPaymentProtection protection)
	{
		if (document.TenantId is not { } school) throw new BusinessException(HRErrorCodes.PayslipConflict);
		document.SetProperty(IssuedDestination, protection.BankRevision(school, document.Id, document.EmployeeId,
			null, null, details?.BankName, details?.BranchName, details?.AccountHolderName, details?.AccountNumber, details?.IfscCode));
	}

	internal static bool HasChanged(ExtraPropertyDictionary issued, string fingerprint) =>
		!issued.TryGetValue(IssuedDestination, out var original) || original is not string revision || revision != fingerprint;

	internal static void EnsureReviewed(CreateSalaryBankSheetDto input, System.Collections.Generic.IReadOnlyList<SalaryPaymentReader.Payslip> included)
	{
		if (included.Count == 0 || included.Count != input.DocumentIds.Count || input.BankRevisions?.Count != included.Count)
			throw new BusinessException(HRErrorCodes.SalaryBankSheetChanged);
		foreach (var row in included)
		{
			if (row.BankRevision == null || !input.BankRevisions.TryGetValue(row.DocumentId, out var supplied) ||
				supplied != row.BankRevision || (row.BankDetailsChanged && !input.ConfirmChangedDetails))
				throw new BusinessException(HRErrorCodes.SalaryBankSheetChanged);
		}
	}
}
