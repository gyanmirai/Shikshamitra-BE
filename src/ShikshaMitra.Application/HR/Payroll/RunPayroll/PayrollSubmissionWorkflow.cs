using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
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
	PayrollSubmissionEvidence evidence,
	PayrollPreviewReviewGuard previews,
	PayrollAcademicYearScopeResolver academicYears,
	PayrollSnapshotLockProvider monthLocks,
	IPayrollInputRevisionStore revisions,
	IRepository<PayrollSubmission, Guid> submissions,
	IRepository<PayrollSubmissionEmployee, Guid> submissionRows,
	IRepository<PayrollEmployeeClaim, Guid> claims,
	IRepository<PayrollCommandReceipt, Guid> receipts,
	IRepository<PayrollPreviewEmployee, Guid> previewRows,
	IRepository<PayrollRunReview, Guid> reviews,
	IRepository<PayrollRunItemSnapshot, Guid> snapshots,
	ISalarySlipRepository salarySlips,
	PayrollLockBatchProcessor processor,
	PayslipIssuanceService issuance,
	EsiContinuityInvalidator continuity,
	HrAuditWriter audit) : ApplicationService
{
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
			var fingerprint = PayrollSubmissionEvidence.Fingerprint(new { id, command.ExpectedVersion, reason });
			var replay = await ReplayAsync(action, command.CommandKey, fingerprint);
			if (replay != null) return replay;
			if (batch.Version != command.ExpectedVersion || batch.State != PayrollSubmission.Pending)
				throw new BusinessException("PAYROLL_SUBMISSION_VERSION_CONFLICT");
			if ((action is "withdraw" or "return") && string.IsNullOrEmpty(reason))
				throw new BusinessException("PAYROLL_CHANGE_REASON_REQUIRED");
			var sectionReview = batch.StageId.HasValue;
			if ((action == "finalize" && (sectionReview || setting?.Mode != PayrollApprovalSettings.Active)) ||
				(action == "review" && (!sectionReview || setting?.Mode != PayrollApprovalSettings.SectionReview)))
				throw new BusinessException("PAYROLL_WORKFLOW_NOT_ACTIVE");
			var ids = rows.Select(x => x.EmployeeId).ToList();
			var activeClaims = await ReadClaimsAsync(month, ids);
			if (activeClaims.Count != rows.Count || activeClaims.Any(x => x.SubmissionId != batch.Id))
				throw new BusinessException("PAYROLL_SUBMISSION_CLAIM_MISMATCH");

			var verified = action is "finalize" or "review" or "return-stale" ? await ReadCurrentAsync(batch, rows, revision) : null;
			if (action == "return-stale" && verified != null)
				throw new BusinessException("PAYROLL_SUBMISSION_IS_CURRENT");
			var stale = verified == null && (action is "finalize" or "review" or "return-stale");
			if (action == "finalize" && verified != null)
			{
				try { await IssueAsync(batch, verified); }
				catch (Exception failure) when (failure is not OperationCanceledException)
				{
					throw new BusinessException("PAYROLL_BATCH_ISSUANCE_FAILED", innerException: failure);
				}
			}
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
			return await RecordAsync(batch, setting, roles, action, command.CommandKey, fingerprint, reason, false);
		});
	}

	private async Task IssueAsync(PayrollSubmission batch, List<PayrollVerifiedRow> verified)
	{
		var selected = verified.Select(x => new PayrollTargetEmployee(x.Preview.EmployeeId, x.Preview.EmployeeCode, x.Preview.EmployeeName)).ToList();
		await issuance.EnsureSchoolConfiguredAsync();
		var result = await processor.ProcessAsync(selected, verified.ToDictionary(x => x.Preview.EmployeeId, x => x.Snapshot),
			batch.Month, requireAll: true);
		var ids = selected.Select(x => x.Id).ToList();
		var issued = (await salarySlips.GetByMonthAsync(batch.Month))
			.Where(x => ids.Contains(x.EmployeeId) && x.Status == SalarySlipStatus.Finalized).ToList();
		if (result.GeneratedCount != batch.StaffCount || issued.Count != batch.StaffCount ||
			issued.Sum(x => x.NetSalary) != batch.NetPay)
			throw new BusinessException("PAYROLL_SUBMISSION_ISSUANCE_MISMATCH");
		await continuity.InvalidateAsync(batch.Month, ids);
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
		await monthLocks.WithMonthLockAsync(period, async checkLease =>
		{
			using var unit = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions
			{ IsTransactional = true, IsolationLevel = IsolationLevel.RepeatableRead }, requiresNew: true);
			var revision = await revisions.LockAsync();
			var result = await action(revision);
			await checkLease();
			await unit.CompleteAsync();
			return result;
		});

	private async Task<PayrollSubmissionDto?> ReplayAsync(string command, Guid key, string fingerprint)
	{
		var receipt = await receipts.FindAsync(x => x.ActorId == access.ActorId && x.Command == command && x.Key == key);
		if (receipt == null) return null;
		if (receipt.Fingerprint != fingerprint) throw new BusinessException("PAYROLL_COMMAND_KEY_CONFLICT");
		var batch = await GetBatchAsync(receipt.ResultId);
		var roles = await ReadRolesAsync(batch, await access.ReadSettingsAsync(), await ReadRowsAsync(batch));
		if (!roles.CanRead) throw new AbpAuthorizationException();
		return JsonSerializer.Deserialize<PayrollSubmissionDto>(receipt.ResultJson);
	}

	private async Task<PayrollSubmissionDto> RecordAsync(PayrollSubmission batch, PayrollApprovalSettings? setting, SubmissionRoles roles,
		string command, Guid key, string fingerprint, string? reason, bool stale)
	{
		var dto = await DescribeAsync(batch, roles, setting, stale);
		await receipts.InsertAsync(new PayrollCommandReceipt(GuidGenerator.Create(), access.TenantId, access.ActorId,
			command, key, fingerprint, batch.Id, JsonSerializer.Serialize(dto)));
		await WriteAuditAsync(batch, setting, command, reason);
		return dto;
	}

	private async Task WriteAuditAsync(PayrollSubmission batch, PayrollApprovalSettings? setting, string command, string? reason) =>
		await audit.WriteAsync(batch.AcademicYearId, "payroll_submission", batch.Id, batch.Month, command,
			$"Payroll batch {batch.State.ToLowerInvariant()}.", reason,
			context: new { batch.Version, batch.StaffCount, batch.ApproverId, batch.StageId, batch.ReviewerRoleId,
				SettingsVersion = setting?.Version, batch.ReasonCode });
}
