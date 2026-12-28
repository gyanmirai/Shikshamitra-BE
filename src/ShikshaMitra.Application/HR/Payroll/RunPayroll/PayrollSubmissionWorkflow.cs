using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

[RemoteService(false)]
public partial class PayrollSubmissionWorkflow(
	PayrollApprovalAccess access,
	PayrollAcademicYearScopeResolver academicYears,
	Lazy<PayrollSnapshotLockProvider> monthLocks,
	IPayrollInputRevisionStore revisions,
	IRepository<PayrollSubmission, Guid> submissions,
	IRepository<PayrollSubmissionEmployee, Guid> submissionRows,
	IRepository<PayrollEmployeeClaim, Guid> claims,
	Lazy<IRepository<PayrollCommandReceipt, Guid>> receipts,
	IRepository<PayrollPreviewEmployee, Guid> previewRows,
	IRepository<PayrollRunReview, Guid> reviews,
	IRepository<PayrollRunItemSnapshot, Guid> snapshots,
	Lazy<ISalarySlipRepository> salarySlips,
	Lazy<HrAuditWriter> audit) : ApplicationService
{
	// Approval reads can complete without constructing the funding, issuance or notification workflows.
	private PayrollLockBatchProcessor Processor => LazyServiceProvider.LazyGetRequiredService<PayrollLockBatchProcessor>();
	private PayrollFinanceFunding Funding => LazyServiceProvider.LazyGetRequiredService<PayrollFinanceFunding>();
	private PayrollLockReceipts ReceiptDocuments => LazyServiceProvider.LazyGetRequiredService<PayrollLockReceipts>();
	private PayslipIssuanceService Issuance => LazyServiceProvider.LazyGetRequiredService<PayslipIssuanceService>();
	private EsiContinuityInvalidator Continuity => LazyServiceProvider.LazyGetRequiredService<EsiContinuityInvalidator>();
	private HrNotificationCapture Notifications => LazyServiceProvider.LazyGetRequiredService<HrNotificationCapture>();
	private PayrollPreviewReviewGuard Previews => LazyServiceProvider.LazyGetRequiredService<PayrollPreviewReviewGuard>();
	private PayrollSubmissionEvidence Evidence => LazyServiceProvider.LazyGetRequiredService<PayrollSubmissionEvidence>();
	private PayrollReviewContinuity ReviewEvidence => LazyServiceProvider.LazyGetRequiredService<PayrollReviewContinuity>();

	internal async Task<PayrollSubmissionDto> ResolveAsync(Guid id, string action, ResolvePayrollSubmissionCommand command)
	{
		if (action is not ("finalize" or "review" or "withdraw" or "return" or "return-stale") || command.CommandKey == Guid.Empty)
			throw new BusinessException("PAYROLL_SUBMISSION_COMMAND_INVALID");
		var month = (await GetBatchAsync(id)).Month;
		return await UnderFenceAsync(month, async revision =>
		{
			var batch = await GetBatchAsync(id);
			var rows = await ReadRowsAsync(batch);
			var setting = await access.ReadSettingsAsync();
			var roles = await ReadRolesAsync(batch, setting, rows);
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
			var replay = await ReplayAsync(action, command.CommandKey, fingerprint);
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
				await WithdrawCycleAsync(batch, rows, setting!, reason!);
				return await RecordAsync(batch, setting, roles, action, command.CommandKey, fingerprint, reason, false);
			}
			if ((action == "finalize" && (sectionReview || setting?.Mode is not (PayrollApprovalSettings.Active or PayrollApprovalSettings.Combined))) ||
				(action == "review" && (!sectionReview || setting?.Mode is not (PayrollApprovalSettings.SectionReview or PayrollApprovalSettings.Combined))))
				throw new BusinessException("PAYROLL_WORKFLOW_NOT_ACTIVE");
			var ids = rows.Select(x => x.EmployeeId).ToList();
			var activeClaims = await ReadClaimsAsync(month, ids);
			if (activeClaims.Count != rows.Count || activeClaims.Any(x => x.SubmissionId != batch.Id))
				throw new BusinessException("PAYROLL_SUBMISSION_CLAIM_MISMATCH");

			var verified = action is "finalize" or "review" or "return-stale" || command.EmployeeIds != null ? await ReadCurrentAsync(batch, rows, revision) : null;
			if (action == "return-stale" && verified != null)
				throw new BusinessException("PAYROLL_SUBMISSION_IS_CURRENT");
			var stale = verified == null && (action is "finalize" or "review" or "return-stale");
			IReadOnlyList<PayrollReceiptOutcome> issued = [];
			if (action == "finalize" && verified != null)
			{
				var payingBank = await Funding.RequireFundsAsync(batch.AcademicYearId ?? throw new BusinessException("Finance:PayrollCategoryMissing"),
					command.BankAccountId, verified.Sum(x => x.Snapshot.NetPay));
				try { issued = await IssueAsync(batch, verified, payingBank.Id); }
				catch (Exception failure) when (failure is not OperationCanceledException)
				{
					throw new BusinessException("PAYROLL_BATCH_ISSUANCE_FAILED", innerException: failure);
				}
				await Funding.RecordAsync(payingBank, batch.Id, batch.Month, batch.NetPay, batch.StaffCount);
			}
			if (batch.CycleId.HasValue && (sectionReview || action == "return"))
				return await ResolveCycleAsync(batch, setting!, roles, command, action, fingerprint, reason, ids, activeClaims,
					stale || (command.EmployeeIds != null && verified == null));
			if (stale && !sectionReview) await ClearStaleReviewsAsync(batch, ids);
			var nextState = action == "withdraw" ? PayrollSubmission.Withdrawn
				: action == "finalize" && !stale ? PayrollSubmission.Finalized
				: action == "review" && !stale ? PayrollSubmission.Reviewed : PayrollSubmission.Returned;
			batch.Resolve(command.ExpectedVersion, nextState, Clock.Now, stale ? "EvidenceChanged" : action,
				access.ActorId, reason);
			await submissions.UpdateAsync(batch);
			foreach (var claim in activeClaims)
			{
				claim.Release(batch.Id);
				await claims.UpdateAsync(claim);
			}
			var result = await RecordAsync(batch, setting, roles, action, command.CommandKey, fingerprint, reason, false,
				ids, issued);
			await Notifications.PayrollChangedAsync(batch);
			return result;
		});
	}

	private async Task<IReadOnlyList<PayrollReceiptOutcome>> IssueAsync(PayrollSubmission batch, List<PayrollVerifiedRow> verified, Guid bankAccountId)
	{
		var selected = verified.Select(x => new PayrollTargetEmployee(x.Preview.EmployeeId, x.Preview.EmployeeCode, x.Preview.EmployeeName)).ToList();
		await Issuance.EnsureSchoolConfiguredAsync();
		var result = await Processor.ProcessAsync(selected, verified.ToDictionary(x => x.Preview.EmployeeId, x => x.Snapshot),
			batch.Month, new PayrollExpenseLink(batch.Id, bankAccountId), requireAll: true);
		var ids = selected.Select(x => x.Id).ToList();
		var issued = (await salarySlips.Value.GetIssuedSummariesAsync(batch.Month, ids))
			.Where(x => x.Status == SalarySlipStatus.Finalized).ToList();
		if (result.GeneratedCount != batch.StaffCount || issued.Count != batch.StaffCount ||
			issued.Sum(x => x.NetSalary) != batch.NetPay)
			throw new BusinessException("PAYROLL_SUBMISSION_ISSUANCE_MISMATCH");
		await Continuity.InvalidateAsync(batch.Month, ids);
		return result.Outcomes;
	}

	private async Task ClearStaleReviewsAsync(PayrollSubmission batch, IReadOnlyCollection<Guid> ids)
	{
		var stale = await AsyncExecuter.ToListAsync((await reviews.GetQueryableAsync())
			.Where(x => x.PreviewRunId == batch.SourceRunId && ids.Contains(x.EmployeeId)));
		var current = (await AsyncExecuter.ToListAsync((await snapshots.GetQueryableAsync())
			.Where(x => x.MonthYear == batch.Month && ids.Contains(x.EmployeeId) && !x.IsLocked))).ToDictionary(x => x.EmployeeId);
		foreach (var mark in stale)
		{
			if (current.TryGetValue(mark.EmployeeId, out var snapshot) && snapshot.ReviewedAt == mark.ReviewedAt &&
				snapshot.ReviewedByUserId == mark.ReviewedByUserId)
			{
				snapshot.MarkPending();
				await snapshots.UpdateAsync(snapshot);
			}
			await reviews.DeleteAsync(mark);
		}
	}

	private async Task<T> UnderFenceAsync<T>(string period, Func<Guid, Task<T>> action) =>
		await monthLocks.Value.WithMonthLockAsync(period, async checkLease =>
		{
			using var unit = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions
			{ IsTransactional = true, IsolationLevel = IsolationLevel.RepeatableRead }, requiresNew: true);
			var revision = await revisions.LockMonthAsync(period);
			var result = await action(revision);
			await checkLease();
			await unit.CompleteAsync();
			return result;
		});

	private async Task WriteAuditAsync(PayrollSubmission batch, PayrollApprovalSettings? setting, string command, string? reason) =>
		await audit.Value.WriteAsync(batch.AcademicYearId, "payroll_submission", batch.Id, batch.Month, command,
			$"Payroll batch {batch.State.ToLowerInvariant()}.", reason,
			context: new { batch.Version, batch.StaffCount, batch.ApproverId, batch.StageId, batch.ReviewerRoleId,
				SettingsVersion = setting?.Version, batch.ReasonCode, batch.CycleId, batch.ReturnedEmployeeIds });
}
