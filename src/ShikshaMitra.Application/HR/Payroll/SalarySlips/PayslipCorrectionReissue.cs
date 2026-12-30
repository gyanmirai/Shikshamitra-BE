using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>Reconciles the unpaid difference before issuing a new revision in the same transaction.</summary>
public class PayslipCorrectionReissue(
	IRepository<PayrollRunItemSnapshot, Guid> snapshots,
	PayslipCorrectionCalculator calculator,
	PayrollFinanceFunding funding,
	SalarySlipSnapshotWriter writer,
	PayslipIssuanceService issuance) : ITransientDependency
{
	internal async Task<(PayslipDocument Result, bool HadEsiEvidence)> IssueAsync(
		PayslipCorrection correction, SalarySlip slip, PayslipDocument source)
	{
		if (slip.Status != SalarySlipStatus.Finalized) throw new BusinessException(HRErrorCodes.PayslipConflict);
		var (_, candidate) = await calculator.VerifyAsync(correction, slip);
		var snapshot = await snapshots.GetAsync(x => x.EmployeeId == correction.EmployeeId && x.MonthYear == correction.SourceMonth);
		var hadEsiEvidence = snapshot.EmployeeStateInsuranceRuleId.HasValue || slip.EmployeeStateInsuranceRuleId.HasValue;
		PayslipCorrectionCalculator.PopulateCheckedSnapshot(correction, snapshot, candidate);
		var earnings = PayrollSnapshotComponentParser.BuildSalarySlipLineItems(snapshot.EarningComponentsJson);
		var deductions = PayrollSnapshotComponentParser.BuildSalarySlipLineItems(snapshot.DeductionComponentsJson);
		PayrollSnapshotTotalGuard.EnsureMatchesLineItems(snapshot, earnings, deductions);
		snapshot.IsLocked = true;
		snapshot.MarkReviewed(correction.ReviewedBy!.Value, correction.ReviewedAt!.Value);
		await funding.RecordCorrectionAsync(slip, correction.Id, earnings.Sum(x => x.Amount) - deductions.Sum(x => x.Amount) - slip.NetSalary);
		await writer.ApplyUnpaidCorrectionAsync(slip, snapshot, earnings, deductions,
			PayrollSnapshotComponentParser.BuildSalarySlipLineItems(snapshot.EmployerContributionsJson),
			SalarySlipSnapshotMatcher.ParseDayCalculationMode(snapshot.DayCalculationMode));
		await snapshots.UpdateAsync(snapshot, autoSave: true);
		var result = await issuance.IssueCorrectionAsync(slip, source, correction.Id, correction.Reason);
		return (result, hadEsiEvidence);
	}
}
