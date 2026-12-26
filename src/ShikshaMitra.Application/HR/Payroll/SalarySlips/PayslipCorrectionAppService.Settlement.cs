using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public partial class PayslipCorrectionAppService
{
	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> ApplyAsync(Guid id, PayslipCorrectionActionDto input)
	{
		await EnsureCompleteAsync();
		await fence.LockAsync();
		var correction = await corrections.GetAsync(id);
		var revision = await fence.LockMonthAsync(correction.SourceMonth);
		await access.EnsureEmployeeWriteAllowedAsync(correction.EmployeeId);
		var source = await documents.GetAsync(correction.SourceDocumentId);
		var fingerprint = PayrollSubmissionEvidence.Fingerprint(new { id, input.ConcurrencyStamp });
		var replay = await commandReceipts.ReplayAsync<PayslipCorrectionDto>(PayslipCommandReceipts.Apply, id, source, fingerprint, correction);
		var basis = await ValidateReplaySourceAsync(correction, source, exactReplay: replay is not null);
		if (replay is not null) return replay;
		if (correction.Status == "APPLIED")
		{
			if (basis is not null || !correction.ResultDocumentId.HasValue) throw new BusinessException(HRErrorCodes.PayslipConflict);
			return ToDto(correction);
		}
		await approval.EnsureCanCompleteAsync(correction);
		correction = await LoadForChangeAsync(id, input.ConcurrencyStamp);
		if (correction.Status != "REVIEWED" || correction.InputRevision != revision)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var slip = await slips.GetAsync(correction.SalarySlipId);
		if (slip.Status != SalarySlipStatus.Finalized) throw new BusinessException(HRErrorCodes.PayslipConflict);
		var candidate = await RecalculateAsync(correction);
		EnsureSameCalculation(candidate, JsonSerializer.Deserialize<RunPayrollItem>(correction.CandidateJson!)!);
		var snapshot = await snapshots.GetAsync(x => x.EmployeeId == correction.EmployeeId && x.MonthYear == correction.SourceMonth);
		var hadEsiEvidence = snapshot.EmployeeStateInsuranceRuleId.HasValue || slip.EmployeeStateInsuranceRuleId.HasValue;
		PayrollRunProjection.ApplySnapshotValues(snapshot, candidate, JsonSerializer.Serialize(candidate.IssueCodes),
			JsonSerializer.Serialize(candidate.AttendancePolicyWarnings), JsonSerializer.Serialize(candidate.EarningComponents),
			JsonSerializer.Serialize(candidate.DeductionComponents), JsonSerializer.Serialize(candidate.EmployerContributions),
			JsonSerializer.Serialize(candidate.PayrollAdjustments));
		PayrollLockPreconditionGuard.EnsureNoBlockingSetupIssues([correction.EmployeeId],
			new Dictionary<Guid, PayrollRunItemSnapshot> { [correction.EmployeeId] = snapshot }, correction.SourceMonth);
		var earnings = PayrollSnapshotComponentParser.BuildSalarySlipLineItems(snapshot.EarningComponentsJson);
		var deductions = PayrollSnapshotComponentParser.BuildSalarySlipLineItems(snapshot.DeductionComponentsJson);
		PayrollSnapshotTotalGuard.EnsureMatchesLineItems(snapshot, earnings, deductions);
		snapshot.IsLocked = true;
		snapshot.MarkReviewed(correction.ReviewedBy!.Value, correction.ReviewedAt!.Value);
		await Funding.RecordCorrectionAsync(slip, correction.Id, earnings.Sum(x => x.Amount) - deductions.Sum(x => x.Amount) - slip.NetSalary);
		await Writer.ApplyUnpaidCorrectionAsync(slip, snapshot, earnings, deductions,
			PayrollSnapshotComponentParser.BuildSalarySlipLineItems(snapshot.EmployerContributionsJson),
			SalarySlipSnapshotMatcher.ParseDayCalculationMode(snapshot.DayCalculationMode));
		await snapshots.UpdateAsync(snapshot, autoSave: true);
		var result = await Issuance.IssueCorrectionAsync(slip, source, correction.Id, correction.Reason);
		correction.Complete(revision, CurrentUser.Id ?? Guid.Empty, Clock.Now, result.Id, null);
		await corrections.UpdateAsync(correction, autoSave: true);
		await approval.RecordAsync(correction);
		await Continuity.InvalidateAsync(correction.SourceMonth, [correction.EmployeeId],
			hadEsiEvidence ? [correction.EmployeeId] : []);
		await RehirePay.InvalidateReturningPayrollAsync(correction.EmployeeId, correction.SourceMonth);
		var response = ToDto(correction);
		if (basis is not null)
			await commandReceipts.RecordAsync(PayslipCommandReceipts.Apply, id, source, fingerprint, id, response, result, correction);
		await Notifications.PayslipCorrectedAsync(result);
		return response;
	}
	private async Task<FrozenPayrollAttendanceBasis?> ValidateReplaySourceAsync(PayslipCorrection correction,
		PayslipDocument source, bool exactReplay)
	{
		if (!exactReplay && correction.Status == "APPLIED" &&
			(correction.CorrectionBasisVersion.HasValue || source.CorrectionBasisVersion.HasValue))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var basis = await ReadDocumentBasisAsync(source, exactReplay);
		EnsureCorrectionSource(correction, source, basis);
		return basis;
	}

	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> SettleAsync(Guid id, SettlePayslipCorrectionDto input)
	{
		await EnsureCompleteAsync();
		await fence.LockAsync();
		var correction = await corrections.GetAsync(id);
		var revision = await fence.LockMonthAsync(correction.SourceMonth);
		await access.EnsureEmployeeWriteAllowedAsync(correction.EmployeeId);
		var source = await documents.GetAsync(correction.SourceDocumentId);
		var fingerprint = PayrollSubmissionEvidence.Fingerprint(new { id, input.ConcurrencyStamp, input.TargetMonth, input.PreviewRunId });
		var replay = await commandReceipts.ReplayAsync<PayslipCorrectionDto>(PayslipCommandReceipts.Settle, id, source, fingerprint, correction, input.PreviewRunId);
		var basis = await ValidateReplaySourceAsync(correction, source, exactReplay: replay is not null);
		if (replay is not null) return replay;
		if (correction.Status == "APPLIED")
		{
			if (basis is not null || correction.ResultDocumentId.HasValue || correction.SettlementMonth != input.TargetMonth)
				throw new BusinessException(HRErrorCodes.PayslipConflict);
			return ToDto(correction);
		}
		await approval.EnsureCanCompleteAsync(correction);
		correction = await LoadForChangeAsync(id, input.ConcurrencyStamp);
		if (correction.Status != "REVIEWED" || correction.InputRevision != revision ||
			(await slips.GetAsync(correction.SalarySlipId)).Status != SalarySlipStatus.Paid ||
			!DateTime.TryParseExact(input.TargetMonth, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture,
				System.Globalization.DateTimeStyles.None, out var targetMonth) ||
			string.CompareOrdinal(input.TargetMonth, correction.SourceMonth) <= 0)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var eligible = await EmployeeScope.ResolveScopedTargetIdsAsync(targetMonth.Year, targetMonth.Month, [correction.EmployeeId]);
		if (eligible.Count != 1) throw new BusinessException(HRErrorCodes.PayrollPreviewNotFound);
		var targetRevision = await fence.LockMonthAsync(input.TargetMonth);
		var run = await previewRuns.GetAsync(input.PreviewRunId);
		var previews = LazyServiceProvider.LazyGetRequiredService<PayrollPreviewRunAppService>();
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
		EnsureSameCalculation(JsonSerializer.Deserialize<RunPayrollItem>(correction.CandidateJson!)!, await RecalculateAsync(correction));
		PayslipSettlementProjection.Apply(targetItem, correction);
		correction.Complete(revision, CurrentUser.Id ?? Guid.Empty, Clock.Now, null, input.TargetMonth);
		await corrections.UpdateAsync(correction);
		await approval.RecordAsync(correction);
		foreach (var affected in await previewRuns.GetListAsync(x => x.Month == input.TargetMonth &&
			(x.Status == "QUEUED" || x.Status == "RUNNING" || x.Status == "SUCCEEDED")))
		{
			affected.Supersede(Clock.Now);
			await previewRuns.UpdateAsync(affected);
		}
		foreach (var review in await payrollReviews.GetListAsync(x => x.EmployeeId == correction.EmployeeId && x.MonthYear == input.TargetMonth))
			await payrollReviews.DeleteAsync(review);
		await snapshots.DeleteAsync(target);
		await Continuity.InvalidateAsync(correction.SourceMonth, [correction.EmployeeId], [correction.EmployeeId]);
		await RehirePay.InvalidateReturningPayrollAsync(correction.EmployeeId, correction.SourceMonth);
		var response = ToDto(correction);
		if (basis is not null)
			await commandReceipts.RecordAsync(PayslipCommandReceipts.Settle, id, source, fingerprint, id, response, correction: correction, settlementPreviewId: run.Id);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return response;
	}
}
