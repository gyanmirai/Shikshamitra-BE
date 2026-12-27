using System;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>Validates a later open payroll and invalidates its preview once the paid correction is recorded.</summary>
public class PayslipCorrectionSettlement(
	PayrollScopedEmployeeResolver employeeScope,
	IPayrollInputRevisionStore fence,
	IRepository<PayrollPreviewRun, Guid> previewRuns,
	PayrollPreviewRunAppService previews,
	IRepository<PayrollRunItemSnapshot, Guid> snapshots,
	ISalarySlipRepository slips,
	IRepository<PayrollPreviewEmployee, Guid> previewEmployees,
	IRepository<PayrollRunReview, Guid> payrollReviews,
	PayslipCorrectionCalculator calculator,
	IClock clock) : ITransientDependency
{
	internal async Task<PayrollRunItemSnapshot> PrepareAsync(PayslipCorrection correction, SalarySlip slip,
		SettlePayslipCorrectionDto input)
	{
		if (slip.Status != SalarySlipStatus.Paid ||
			!DateTime.TryParseExact(input.TargetMonth, "yyyy-MM", CultureInfo.InvariantCulture,
				DateTimeStyles.None, out var targetMonth) ||
			string.CompareOrdinal(input.TargetMonth, correction.SourceMonth) <= 0)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var eligible = await employeeScope.ResolveScopedTargetIdsAsync(targetMonth.Year, targetMonth.Month, [correction.EmployeeId]);
		if (eligible.Count != 1) throw new BusinessException(HRErrorCodes.PayrollPreviewNotFound);
		var targetRevision = await fence.LockMonthAsync(input.TargetMonth);
		var run = await previewRuns.GetAsync(input.PreviewRunId);
		if (run.Month != input.TargetMonth || run.Status != "SUCCEEDED" || run.InputRevision != targetRevision ||
			!run.HasCurrentCalculationVersion || !await previews.IsLatestCompletedRunAsync(run))
			throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		var target = await snapshots.FindAsync(x => x.EmployeeId == correction.EmployeeId && x.MonthYear == input.TargetMonth);
		if (target == null || target.IsLocked || await slips.AnyAsync(x => x.EmployeeId == correction.EmployeeId &&
			x.MonthYear == input.TargetMonth && (x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid)))
			throw new BusinessException(HRErrorCodes.PayslipConflict).WithData("reason", "Select a calculated, unlocked later payroll.");
		var row = await previewEmployees.GetAsync(x => x.RunId == run.Id && x.EmployeeId == correction.EmployeeId);
		if (!FrozenPayrollAttendanceBasis.MatchesPreview(row, target, targetRevision))
			throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		var targetItem = JsonSerializer.Deserialize<RunPayrollItem>(row.ItemJson)!;
		await calculator.VerifyAsync(correction, slip);
		PayslipSettlementProjection.Apply(targetItem, correction);
		return target;
	}

	internal async Task InvalidateAsync(PayrollRunItemSnapshot target)
	{
		foreach (var affected in await previewRuns.GetListAsync(x => x.Month == target.MonthYear &&
			(x.Status == "QUEUED" || x.Status == "RUNNING" || x.Status == "SUCCEEDED")))
		{
			affected.Supersede(clock.Now);
			await previewRuns.UpdateAsync(affected);
		}
		foreach (var review in await payrollReviews.GetListAsync(x => x.EmployeeId == target.EmployeeId && x.MonthYear == target.MonthYear))
			await payrollReviews.DeleteAsync(review);
		await snapshots.DeleteAsync(target);
	}
}
