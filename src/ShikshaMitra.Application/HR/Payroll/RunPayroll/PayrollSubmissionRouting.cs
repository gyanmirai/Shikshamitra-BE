using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Notifications;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollSubmissionRouting(
	PayrollApprovalAccess access,
	PayrollSubmissionReader reader,
	PayrollSubmissionCycles cycles,
	PayrollSubmissionBatchStore batches,
	IRepository<PayrollSubmission, Guid> submissions,
	PayrollSubmissionEvidence evidence,
	PayrollReviewContinuity reviewEvidence,
	PayrollPreviewReviewGuard previews,
	PayrollSubmissionJournal journal,
	HrNotificationCapture notifications,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<Guid> SelectApproverAsync(PayrollApprovalSettings setting, List<Guid> ids)
	{
		foreach (var candidate in new[] { setting.ApproverId, setting.AlternateApproverId })
		{
			if (candidate is Guid user && user != access.ActorId && await access.CanBeDesignatedApproverAsync(user)
				&& await access.CoversAsync(user, ids)) return user;
		}
		throw new BusinessException("PAYROLL_APPROVER_UNAVAILABLE");
	}

	internal async Task<List<PayrollSubmissionDto>> CreateReviewsAsync(SubmitPayrollCommand command, string period,
		Guid? academicYear, Guid revision, List<Guid> ids, PayrollApprovalSettings setting)
	{
		var combined = setting.Mode == PayrollApprovalSettings.Combined;
		var previous = combined ? await FindCorrectionAsync(period, ids) : null;
		var selected = ids.ToHashSet();
		if (previous != null)
		{
			ids = (await reader.ReadRowsAsync(previous)).Select(x => x.EmployeeId).ToList();
			if (previous.SubmitterId != access.ActorId || previous.AcademicYearId != academicYear ||
				!await access.CoversAsync(access.ActorId, ids)) throw new AbpAuthorizationException();
		}

		await previews.EnsureCurrentAsync(command.PreviewRunId, period, academicYear, ids);
		var ready = await evidence.ReadCurrentAsync(access.TenantId, command.PreviewRunId, revision, period, academicYear, ids)
			?? throw new BusinessException("PAYROLL_SUBMISSION_REVIEW_REQUIRED");
		var routes = access.SectionRoutes(setting);
		var assignments = previous?.GetProperty<string>("ReviewSections") is { } json
			? JsonSerializer.Deserialize<Dictionary<Guid, Guid>>(json)! : [];
		foreach (var (id, stage) in command.SectionAssignments ?? [])
		{
			if (!selected.Contains(id)) throw new BusinessException("PAYROLL_SECTION_ROUTE_INVALID");
			assignments[id] = stage;
		}
		var nonTeaching = combined ? ready.Where(x => x.EmployeeGroup == EmployeeGroupType.NonTeaching && !x.Item.IsTeaching)
			.Select(x => x.Item.EmployeeId).ToHashSet() : null;
		var stages = await access.ResolveSectionRoutesAsync(ids, academicYear, routes, assignments, nonTeaching);
		var roleByStage = routes.ToDictionary(x => x.StageId, x => x.RoleId);
		var results = new List<PayrollSubmissionDto>();
		var staffClaims = (await batches.ReadClaimsAsync(period, ids)).ToDictionary(x => x.EmployeeId);
		PayrollSubmission? parent = null;
		var outstanding = new HashSet<Guid>();
		if (combined)
		{
			var approver = await SelectApproverAsync(setting, ids);
			var facts = await reviewEvidence.ReadEvidenceAsync(ready.ToDictionary(x => x.Item.EmployeeId, x => x.Snapshot));
			var proof = facts.ToDictionary(x => x.Key, x => PayrollSubmissionEvidence.Fingerprint(new { x.Value, Stage = stages[x.Key] }));
			if (previous != null)
			{
				var saved = JsonSerializer.Deserialize<Dictionary<Guid, string>>(previous.GetProperty<string>("ReviewFacts")!)!;
				outstanding = previous.ReturnedEmployeeIds.Except(selected).ToHashSet();
				foreach (var id in ids.Except(outstanding))
					if (!proof.TryGetValue(id, out var digest) || saved.GetValueOrDefault(id) != digest) selected.Add(id);
				if (approver != previous.ApproverId)
					await cycles.RequireIndependentReviewsAsync(previous, approver, selected, outstanding);
				await cycles.ReplaceCycleAsync(previous, setting, staffClaims, selected);
			}
			if (staffClaims.Values.Any(x => x.SubmissionId.HasValue))
				throw new BusinessException("PAYROLL_EMPLOYEE_ALREADY_SUBMITTED");
			parent = await batches.CreateBatchAsync(command, period, academicYear, revision, setting.Version, ready,
				staffClaims, approver, cycleId: previous?.CycleId, parent: true);
			parent.SetProperty("ReviewSections", JsonSerializer.Serialize(assignments));
			parent.SetProperty("StaffSections", JsonSerializer.Serialize(stages));
			parent.SetProperty("ReviewFacts", JsonSerializer.Serialize(proof));
			foreach (var employee in outstanding) staffClaims[employee].Release(parent.Id);
		}
		else if (staffClaims.Values.Any(x => x.SubmissionId.HasValue))
			throw new BusinessException("PAYROLL_EMPLOYEE_ALREADY_SUBMITTED");

		foreach (var section in ready.Where(row => selected.Contains(row.Item.EmployeeId))
			.GroupBy(row => stages[row.Item.EmployeeId]).Where(group => group.Key != Guid.Empty).OrderBy(group => group.Key))
		{
			var role = roleByStage[section.Key];
			var people = section.Select(x => x.Item.EmployeeId).ToList();
			if (!await access.CoversSectionAsync(access.ActorId, section.Key, academicYear, people))
				throw new AbpAuthorizationException();
			if (!await access.HasSectionReviewerAsync(section.Key, role, academicYear, people, parent?.ApproverId))
				throw new BusinessException("PAYROLL_APPROVER_UNAVAILABLE");
			if (parent != null)
				foreach (var id in people) staffClaims[id].Release(parent.Id);
			var batch = await batches.CreateBatchAsync(command, period, academicYear, revision, setting.Version,
				section.ToList(), staffClaims, Guid.Empty, section.Key, role, parent?.CycleId);
			if (parent != null) batch.SetFinalReviewer(parent.ApproverId);
			results.Add(await reader.DescribeAsync(batch, new(true, false, false), setting, false));
			await journal.WriteAuditAsync(batch, setting, "submit-sections", null);
			await notifications.PayrollChangedAsync(batch);
		}
		if (parent != null)
		{
			parent.UpdateReviewProgress(outstanding.Order().ToArray(), results.Count > 0);
			await journal.WriteAuditAsync(parent, setting, "submit-combined", null);
			if (parent.State == PayrollSubmission.Pending) await notifications.PayrollChangedAsync(parent);
			results.Add(await reader.DescribeAsync(parent, new(true, false, false), setting, false));
		}
		return results;
	}

	private async Task<PayrollSubmission?> FindCorrectionAsync(string period, List<Guid> ids)
	{
		var open = await queries.ToListAsync((await submissions.GetQueryableAsync()).Where(x =>
			x.TenantId == access.TenantId && x.Month == period && x.State == PayrollSubmission.Waiting));
		var matches = open.Where(batch => batch.ReturnedEmployeeIds.Intersect(ids).Any()).ToList();
		if (matches.Count == 0) return null;
		if (matches.Count > 1 || ids.Except(matches[0].ReturnedEmployeeIds).Any())
			throw new BusinessException("PAYROLL_RESUBMISSION_INVALID");
		return matches[0];
	}
}
