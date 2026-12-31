using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Notifications;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Resolve an authorized command, verify current evidence and record the decision under the same transaction.</summary>
public class PayrollSubmissionWorkflow(
	PayrollApprovalAccess access,
	PayrollSubmissionReader reader,
	Lazy<PayrollSubmissionCycles> cycles,
	PayrollSubmissionBatchStore batches,
	PayrollSubmissionTransaction transaction,
	PayrollSnapshotReviewInvalidator invalidator,
	Lazy<PayrollSubmissionIssuance> issuance,
	IClock clock,
	Lazy<PayrollSubmissionJournal> journal,
	HrNotificationCapture notifications) : ITransientDependency
{
	internal async Task<PayrollSubmissionDto> ResolveAsync(Guid id, string action, ResolvePayrollSubmissionCommand command)
	{
		if (action is not ("finalize" or "review" or "withdraw" or "return" or "return-stale") || command.CommandKey == Guid.Empty)
			throw new BusinessException("PAYROLL_SUBMISSION_COMMAND_INVALID");
		var month = (await reader.GetBatchAsync(id)).Month;
		return await transaction.UnderFenceAsync(month, async revision =>
		{
			var batch = await reader.GetBatchAsync(id);
			var rows = await reader.ReadRowsAsync(batch);
			var setting = await access.ReadSettingsAsync();
			var roles = await reader.ReadRolesAsync(batch, setting, rows);
			var permitted = action is "withdraw" or "return-stale" ? roles.Submitter || roles.Manager : roles.Approver;
			if (!permitted) throw new AbpAuthorizationException();
			var reason = command.Reason?.Trim();
			var fingerprint = command switch
			{
				{ BankAccountId: not null, EmployeeIds: not null } => PayrollSubmissionEvidence.Fingerprint(new
					{ id, command.ExpectedVersion, reason, command.BankAccountId, selected = command.EmployeeIds.Order() }),
				{ BankAccountId: not null } => PayrollSubmissionEvidence.Fingerprint(new { id, command.ExpectedVersion, reason, command.BankAccountId }),
				{ EmployeeIds: not null } => PayrollSubmissionEvidence.Fingerprint(new { id, command.ExpectedVersion, reason, selected = command.EmployeeIds.Order() }),
				_ => PayrollSubmissionEvidence.Fingerprint(new { id, command.ExpectedVersion, reason })
			};
			var replay = await journal.Value.ReplayAsync(action, command.CommandKey, fingerprint);
			if (replay != null) return replay;
			if (batch.Version != command.ExpectedVersion || (batch.State != PayrollSubmission.Pending &&
				!(batch.State == PayrollSubmission.Waiting && action == "withdraw")))
				throw new BusinessException("PAYROLL_SUBMISSION_VERSION_CONFLICT");
			if ((action is "withdraw" or "return") && string.IsNullOrEmpty(reason))
				throw new BusinessException("PAYROLL_CHANGE_REASON_REQUIRED");
			var sectionReview = batch.StageId.HasValue;
			if (command.EmployeeIds != null && (action != "return" || !batch.CycleId.HasValue))
				throw new BusinessException("PAYROLL_SUBMISSION_SELECTION_INVALID");
			if (batch.CycleId.HasValue && sectionReview && action == "withdraw") throw new AbpAuthorizationException();
			if (batch.State == PayrollSubmission.Waiting)
			{
				await cycles.Value.WithdrawCycleAsync(batch, rows, setting!, reason!);
				return await journal.Value.RecordAsync(batch, setting, roles, action, command.CommandKey, fingerprint, reason, false);
			}
			if ((action == "finalize" && (sectionReview || setting?.Mode is not (PayrollApprovalSettings.Active or PayrollApprovalSettings.Combined))) ||
				(action == "review" && (!sectionReview || setting?.Mode is not (PayrollApprovalSettings.SectionReview or PayrollApprovalSettings.Combined))))
				throw new BusinessException("PAYROLL_WORKFLOW_NOT_ACTIVE");
			var ids = rows.Select(x => x.EmployeeId).ToList();
			var activeClaims = await batches.ReadClaimsAsync(month, ids);
			if (activeClaims.Count != rows.Count || activeClaims.Any(x => x.SubmissionId != batch.Id))
				throw new BusinessException("PAYROLL_SUBMISSION_CLAIM_MISMATCH");

			var verified = action is "finalize" or "review" or "return-stale" || command.EmployeeIds != null ? await reader.ReadCurrentAsync(batch, rows, revision) : null;
			if (action == "return-stale" && verified != null)
				throw new BusinessException("PAYROLL_SUBMISSION_IS_CURRENT");
			var stale = verified == null && (action is "finalize" or "review" or "return-stale");
			IReadOnlyList<PayrollReceiptOutcome> issued = [];
			if (action == "finalize" && verified != null)
				issued = await issuance.Value.FinalizeAsync(batch, verified, command.BankAccountId);
			if (batch.CycleId.HasValue && (sectionReview || action == "return"))
				return await cycles.Value.ResolveCycleAsync(batch, setting!, roles, command, action, fingerprint, reason, ids, activeClaims,
					stale || (command.EmployeeIds != null && verified == null));
			if (stale && !sectionReview) await invalidator.ClearStaleReviewsAsync(batch, ids);
			var nextState = action == "withdraw" ? PayrollSubmission.Withdrawn
				: action == "finalize" && !stale ? PayrollSubmission.Finalized
				: action == "review" && !stale ? PayrollSubmission.Reviewed : PayrollSubmission.Returned;
			batch.Resolve(command.ExpectedVersion, nextState, clock.Now, stale ? "EvidenceChanged" : action,
				access.ActorId, reason);
			await batches.ReleaseAsync(batch, activeClaims);
			var result = await journal.Value.RecordAsync(batch, setting, roles, action, command.CommandKey, fingerprint, reason, false,
				ids, issued);
			await notifications.PayrollChangedAsync(batch);
			return result;
		});
	}
}
