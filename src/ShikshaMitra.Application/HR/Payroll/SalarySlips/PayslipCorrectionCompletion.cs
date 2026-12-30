using System;
using System.Threading.Tasks;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>Unpaid reissue and paid settlement share one receipt, approval and invalidation protocol.</summary>
public class PayslipCorrectionCompletion(
	PayslipCorrectionSourceReader sources,
	PayslipCommandReceipts commandReceipts,
	PayslipCorrectionApproval approval,
	IRepository<PayslipCorrection, Guid> corrections,
	Lazy<PayslipCorrectionReissue> reissue,
	Lazy<PayslipCorrectionSettlement> settlement,
	EsiContinuityInvalidator continuity,
	RehirePayOverlapService rehirePay,
	Lazy<HrNotificationCapture> notifications,
	IClock clock,
	IUnitOfWorkManager units) : ITransientDependency
{
	internal async Task<PayslipCorrectionDto> CompleteAsync(Guid id, string concurrencyStamp, Guid actor,
		SettlePayslipCorrectionDto? target)
	{
		var (correction, source, revision) = await sources.ForCompletionAsync(id);
		var command = target == null ? PayslipCommandReceipts.Apply : PayslipCommandReceipts.Settle;
		var fingerprint = target == null
			? PayrollSubmissionEvidence.Fingerprint(new { id, ConcurrencyStamp = concurrencyStamp })
			: PayrollSubmissionEvidence.Fingerprint(new { id, ConcurrencyStamp = concurrencyStamp, target.TargetMonth, target.PreviewRunId });
		var replay = await commandReceipts.ReplayAsync<PayslipCorrectionDto>(command, id, source, fingerprint, correction, target?.PreviewRunId);
		var basis = await sources.ValidateReplaySourceAsync(correction, source, exactReplay: replay is not null);
		if (replay is not null) return replay;
		if (correction.Status == "APPLIED")
		{
			// Only pre-evidence corrections can have completed without a scoped receipt.
			if (basis is not null || (target == null ? !correction.ResultDocumentId.HasValue
				: correction.ResultDocumentId.HasValue || correction.SettlementMonth != target.TargetMonth))
				throw new BusinessException(HRErrorCodes.PayslipConflict);
			return PayslipCorrectionReader.ToDto(correction);
		}

		await approval.EnsureCanCompleteAsync(correction);
		// Recheck employee scope and the current document after the approval decision.
		correction = await sources.ForWriteAsync(id);
		var slip = await sources.ForChangeAsync(correction, concurrencyStamp);
		if (correction.Status != "REVIEWED" || correction.InputRevision != revision)
			throw new BusinessException(HRErrorCodes.PayslipConflict);

		PayslipDocument? result = null;
		PayrollRunItemSnapshot? targetSnapshot = null;
		var hadEsiEvidence = true;
		if (target == null)
			(result, hadEsiEvidence) = await reissue.Value.IssueAsync(correction, slip, source);
		else
			targetSnapshot = await settlement.Value.PrepareAsync(correction, slip, target);

		correction.Complete(revision, actor, clock.Now, result?.Id, target?.TargetMonth);
		await corrections.UpdateAsync(correction, autoSave: result != null);
		await approval.RecordAsync(correction);
		if (targetSnapshot != null) await settlement.Value.InvalidateAsync(targetSnapshot);
		await continuity.InvalidateAsync(correction.SourceMonth, [correction.EmployeeId],
			hadEsiEvidence ? [correction.EmployeeId] : []);
		await rehirePay.InvalidateReturningPayrollAsync(correction.EmployeeId, correction.SourceMonth);
		var response = PayslipCorrectionReader.ToDto(correction);
		if (basis is not null)
			await commandReceipts.RecordAsync(command, id, source, fingerprint, id, response, result, correction, target?.PreviewRunId);
		if (result != null) await notifications.Value.PayslipCorrectedAsync(result);
		else await units.Current!.SaveChangesAsync();
		return response;
	}
}
