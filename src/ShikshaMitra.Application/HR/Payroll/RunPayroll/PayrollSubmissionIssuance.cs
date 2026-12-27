using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Issue the entire independently reviewed batch or roll back. Direct payroll allows a partial result.</summary>
public class PayrollSubmissionIssuance(
	ISalarySlipRepository salarySlips,
	PayrollLockBatchProcessor processor,
	PayrollFinanceFunding funding,
	PayslipIssuanceService issuance,
	EsiContinuityInvalidator continuity) : ITransientDependency
{
	internal async Task<IReadOnlyList<PayrollReceiptOutcome>> FinalizeAsync(
		PayrollSubmission batch, List<PayrollVerifiedRow> verified, Guid? bankId)
	{
		var payingBank = await funding.RequireFundsAsync(batch.AcademicYearId ?? throw new BusinessException("Finance:PayrollCategoryMissing"),
			bankId, verified.Sum(x => x.Snapshot.NetPay));
		IReadOnlyList<PayrollReceiptOutcome> issued;
		try { issued = await IssueAsync(batch, verified, payingBank.Id); }
		catch (Exception failure) when (failure is not OperationCanceledException)
		{
			throw new BusinessException("PAYROLL_BATCH_ISSUANCE_FAILED", innerException: failure);
		}
		await payingBank.RecordAsync(batch.Id, batch.Month, batch.NetPay, batch.StaffCount);
		return issued;
	}

	private async Task<IReadOnlyList<PayrollReceiptOutcome>> IssueAsync(PayrollSubmission batch, List<PayrollVerifiedRow> verified, Guid bankAccountId)
	{
		var selected = verified.Select(x => new PayrollTargetEmployee(x.Preview.EmployeeId, x.Preview.EmployeeCode, x.Preview.EmployeeName)).ToList();
		await issuance.EnsureSchoolConfiguredAsync();
		var reviewed = verified.ToDictionary(x => x.Preview.EmployeeId, x => x.Snapshot);
		var result = await processor.ProcessAsync(selected, reviewed,
			batch.Month, new PayrollExpenseLink(batch.Id, bankAccountId), requireAll: true);
		var ids = selected.Select(x => x.Id).ToList();
		var issued = (await salarySlips.GetIssuedSummariesAsync(batch.Month, ids))
			.Where(x => x.Status == SalarySlipStatus.Finalized).ToList();
		if (result.GeneratedCount != batch.StaffCount || issued.Count != batch.StaffCount ||
			issued.Sum(x => x.NetSalary) != batch.NetPay ||
			issued.Select(x => x.EmployeeId).Distinct().Count() != ids.Count ||
			issued.Any(x => !reviewed.TryGetValue(x.EmployeeId, out var row) || row.NetPay != x.NetSalary))
			throw new BusinessException("PAYROLL_SUBMISSION_ISSUANCE_MISMATCH");
		await continuity.InvalidateAsync(batch.Month, ids);
		return result.Outcomes;
	}
}
