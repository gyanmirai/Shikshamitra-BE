using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Keep section decisions, claim ownership and the parent approval state consistent.</summary>
public class PayrollSubmissionCycles(
	PayrollApprovalAccess access,
	IRepository<PayrollSubmission, Guid> submissions,
	IRepository<PayrollSubmissionEmployee, Guid> submissionRows,
	PayrollSubmissionBatchStore batches,
	IClock clock,
	PayrollSubmissionJournal journal,
	HrNotificationCapture notifications,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	private async Task<List<PayrollSubmission>> OpenCycleAsync(PayrollSubmission batch)
	{
		var open = await queries.ToListAsync((await submissions.GetQueryableAsync()).Where(x =>
			x.TenantId == access.TenantId && x.Month == batch.Month && x.AcademicYearId == batch.AcademicYearId &&
			(x.State == PayrollSubmission.Waiting || x.State == PayrollSubmission.Pending)));
		return open.Where(x => x.CycleId == batch.CycleId && x.Id != batch.Id).ToList();
	}

	internal async Task<PayrollSubmissionDto> ResolveCycleAsync(PayrollSubmission batch, PayrollApprovalSettings setting,
		PayrollSubmissionRoles roles, ResolvePayrollSubmissionCommand command, string action, string fingerprint, string? reason,
		List<Guid> ids, List<PayrollEmployeeClaim> activeClaims, bool stale)
	{
		if (setting.Mode is not (PayrollApprovalSettings.Combined or PayrollApprovalSettings.CombinedPaused))
			throw new BusinessException("PAYROLL_WORKFLOW_NOT_ACTIVE");
		var open = await OpenCycleAsync(batch);
		var section = batch.StageId.HasValue;
		var parent = section ? open.Single(x => x.State == PayrollSubmission.Waiting) : batch;
		var returned = stale ? ids.ToArray() : action == "return" ? command.EmployeeIds ?? ids.ToArray() : [];
		if (returned.Length != returned.Distinct().Count() || returned.Except(ids).Any() || (action == "return" && returned.Length == 0))
			throw new BusinessException("PAYROLL_SUBMISSION_SELECTION_INVALID");
		var returnedSet = returned.ToHashSet();
		var outstanding = parent.ReturnedEmployeeIds.Union(returnedSet).Order().ToArray();
		foreach (var claim in activeClaims)
		{
			claim.Release(batch.Id);
			if (!returnedSet.Contains(claim.EmployeeId)) claim.Claim(parent.Id);
		}
		if (section)
		{
			batch.RecordReturn(returned);
			batch.Resolve(command.ExpectedVersion, returned.Length == 0 ? PayrollSubmission.Reviewed : PayrollSubmission.Returned,
				clock.Now, stale ? "EvidenceChanged" : action, access.ActorId, reason);
			await submissions.UpdateAsync(batch);
			await notifications.PayrollChangedAsync(batch);
		}
		if (section) parent.UpdateReviewProgress(outstanding, open.Any(x => x.StageId.HasValue));
		else parent.ReturnForCorrection(outstanding, clock.Now, access.ActorId, reason!);
		await submissions.UpdateAsync(parent);
		if (section && parent.State == PayrollSubmission.Pending)
		{
			await journal.WriteAuditAsync(parent, setting, "send-to-principal", null);
			await notifications.PayrollChangedAsync(parent);
		}
		else if (!section) await notifications.PayrollChangedAsync(parent);
		return await journal.RecordAsync(batch, setting, roles, action, command.CommandKey, fingerprint, reason, stale);
	}

	internal async Task RequireIndependentReviewsAsync(PayrollSubmission parent, Guid approver,
		HashSet<Guid> selected, HashSet<Guid> outstanding)
	{
		// A newly assigned principal may have reviewed some staff in an earlier round.
		var decisions = await queries.ToListAsync((await submissions.GetQueryableAsync()).Where(x =>
			x.TenantId == access.TenantId && x.Month == parent.Month && x.AcademicYearId == parent.AcademicYearId &&
			x.StageId.HasValue && x.ResolvedByUserId == approver &&
			(x.State == PayrollSubmission.Reviewed || x.State == PayrollSubmission.Returned)));
		var reviewed = decisions.Where(x => x.CycleId == parent.CycleId).Select(x => x.Id).ToArray();
		if (reviewed.Length == 0) return;
		var staff = await queries.ToListAsync((await submissionRows.GetQueryableAsync())
			.Where(x => x.TenantId == access.TenantId && Enumerable.Contains(reviewed, x.SubmissionId))
			.Select(x => x.EmployeeId).Distinct());
		selected.UnionWith(staff.Except(outstanding));
	}

	internal async Task ReplaceCycleAsync(PayrollSubmission parent, PayrollApprovalSettings setting,
		Dictionary<Guid, PayrollEmployeeClaim> staffClaims, HashSet<Guid> selected)
	{
		var pending = await OpenCycleAsync(parent);
		foreach (var claim in staffClaims.Values)
		{
			if (claim.SubmissionId is not Guid owner) continue;
			if (owner != parent.Id)
			{
				if (!pending.Any(x => x.Id == owner)) throw new BusinessException("PAYROLL_SUBMISSION_CLAIM_MISMATCH");
				selected.Add(claim.EmployeeId);
			}
			claim.Release(owner);
		}
		await CloseSectionsAsync(pending, setting, "Replaced by current payroll review");
		parent.CloseWaiting(PayrollSubmission.Returned, clock.Now, access.ActorId,
			parent.ResolutionReason ?? "Returned staff resubmitted");
		await submissions.UpdateAsync(parent);
		await journal.WriteAuditAsync(parent, setting, "resubmit", null);
	}

	internal async Task WithdrawCycleAsync(PayrollSubmission parent, List<PayrollSubmissionEmployee> rows,
		PayrollApprovalSettings setting, string reason)
	{
		var pending = await OpenCycleAsync(parent);
		foreach (var claim in await batches.ReadClaimsAsync(parent.Month, rows.Select(x => x.EmployeeId).ToList()))
		{
			if (claim.SubmissionId is not Guid owner) continue;
			if (owner != parent.Id && !pending.Any(x => x.Id == owner))
				throw new BusinessException("PAYROLL_SUBMISSION_CLAIM_MISMATCH");
			claim.Release(owner);
		}
		await CloseSectionsAsync(pending, setting, reason);
		parent.CloseWaiting(PayrollSubmission.Withdrawn, clock.Now, access.ActorId, reason);
		await submissions.UpdateAsync(parent);
	}

	private async Task CloseSectionsAsync(List<PayrollSubmission> pending, PayrollApprovalSettings setting, string reason)
	{
		foreach (var child in pending)
		{
			child.Resolve(child.Version, PayrollSubmission.Withdrawn, clock.Now, "withdraw", access.ActorId, reason);
			await submissions.UpdateAsync(child);
			await journal.WriteAuditAsync(child, setting, "withdraw", reason);
		}
	}
}
