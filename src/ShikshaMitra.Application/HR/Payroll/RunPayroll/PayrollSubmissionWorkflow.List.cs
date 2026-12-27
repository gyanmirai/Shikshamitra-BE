using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSubmissionWorkflow
{
	internal async Task<List<PayrollSubmissionDto>> GetListAsync(PayrollPreviewMonthInput input) =>
		(await ReadSubmissionsAsync(input, summaryOnly: false)).Items;

	internal async Task<PayrollSubmissionSummaryDto> GetSummaryAsync(PayrollPreviewMonthInput input) =>
		(await ReadSubmissionsAsync(input, summaryOnly: true)).Summary;

	private async Task<(List<PayrollSubmissionDto> Items, PayrollSubmissionSummaryDto Summary)> ReadSubmissionsAsync(
		PayrollPreviewMonthInput input, bool summaryOnly)
	{
		var (year, month, period) = PayrollRunRules.ParseMonth(input.Month);
		var academicYear = await academicYears.ResolveAsync(input.AcademicYearId, year, month);
		var actor = access.ActorId;
		var tenant = access.TenantId;
		using var history = submissions.DisableTracking();
		using var tracking = submissionRows.DisableTracking();
		var query = (await submissions.GetQueryableAsync()).Where(x => x.TenantId == tenant &&
			x.Month == period && x.AcademicYearId == academicYear);
		if (!await AsyncExecuter.AnyAsync(query)) return ([], new(0, 0, 0, false));

		var manager = await access.CanManageAsync();
		var roleIds = manager && summaryOnly ? [] : await access.GetCurrentRoleIdsAsync(actor);
		if (!manager)
			query = query.Where(x => x.SubmitterId == actor || x.ApproverId == actor ||
				(x.ReviewerRoleId.HasValue && Enumerable.Contains(roleIds, x.ReviewerRoleId.Value)));
		var setting = manager && summaryOnly ? null : await access.ReadSettingsAsync();
		var employees = (await submissionRows.GetQueryableAsync()).Where(x => x.TenantId == tenant);
		List<PayrollSubmissionDto> items = [];
		var total = 0;
		var pendingSections = 0;
		var pendingApprovals = 0;
		var hasCorrections = false;
		bool? canSubmit = null, canReview = null, canApprove = null, canFinalizeSelf = null, sectionSalary = null;
		Guid? revision = null;
		PayrollSubmission? cursor = null;
		const int chunkSize = 64;
		while (true)
		{
			var candidates = cursor == null ? query : query.Where(x => x.SubmittedAt < cursor.SubmittedAt ||
				(x.SubmittedAt == cursor.SubmittedAt && x.Id.CompareTo(cursor.Id) > 0));
			var group = await AsyncExecuter.ToListAsync(candidates.OrderByDescending(x => x.SubmittedAt).ThenBy(x => x.Id).Take(chunkSize));
			if (group.Count == 0) break;

			// Membership is checked before counting a batch. A partial staff scope, the actor's own
			// pay or a missing row excludes the entire submission, even for a workflow manager.
			var batchIds = group.Select(x => x.Id).ToArray();
			var members = await AsyncExecuter.ToListAsync(employees.Where(x => Enumerable.Contains(batchIds, x.SubmissionId))
				.Select(x => new { x.SubmissionId, x.EmployeeId }));
			var employeeIds = members.Select(x => x.EmployeeId).Distinct().ToArray();
			var covered = await access.CoveredEmployeesAsync(actor, employeeIds);
			var byBatch = members.ToLookup(x => x.SubmissionId, x => x.EmployeeId);
			var byStage = new Dictionary<Guid, HashSet<Guid>>();
			var selected = new List<(PayrollSubmission Batch, SubmissionRoles Roles)>();
			foreach (var batch in group)
			{
				var ids = byBatch[batch.Id].ToList();
				if (ids.Count == 0 || ids.Count != batch.StaffCount || ids.Distinct().Count() != ids.Count || !ids.All(covered.Contains))
					continue;

				var submitter = false;
				var approver = false;
				if (!manager || (!summaryOnly && batch.State == PayrollSubmission.Pending))
				{
					submitter = !manager && batch.SubmitterId == actor &&
						(canSubmit ??= await access.CanAsync(actor, Permission.View, Permission.Submit));
					if (batch.StageId is { } stage && batch.ReviewerRoleId is { } role)
					{
						approver = academicYear.HasValue && roleIds.Contains(role) && IsSectionReviewer(batch, actor, setting) &&
							(canReview ??= await access.HasSectionReviewPermissionAsync(actor));
						if (submitter || approver)
						{
							if (!byStage.TryGetValue(stage, out var stageStaff))
								byStage[stage] = stageStaff = await access.CoveredSectionEmployeesAsync(actor, stage, academicYear, employeeIds);
							if (!ids.All(stageStaff.Contains)) submitter = approver = false;
						}
					}
					else if (actor == batch.ApproverId && PayrollApprovalAccess.MatchesRoute(batch, setting))
					{
						approver = batch.SelfFinalization
							? canFinalizeSelf ??= await access.CanApproveAsync(actor, true)
							: canApprove ??= await access.CanApproveAsync(actor, false);
					}
				}
				var roles = new SubmissionRoles(submitter, approver, manager);
				if (!roles.CanRead) continue;
				if (!summaryOnly) selected.Add((batch, roles));
				total++;
				if (batch.State == PayrollSubmission.Pending)
				{
					if (batch.StageId.HasValue) pendingSections++;
					else pendingApprovals++;
				}
				if (batch.State == PayrollSubmission.Waiting && batch.ReturnedEmployeeIds.Length != 0) hasCorrections = true;
			}

			if (selected.Count > 0)
			{
				var pendingIds = selected.Where(x => x.Batch.State == PayrollSubmission.Pending).Select(x => x.Batch.Id).ToArray();
				if (pendingIds.Length != 0) revision ??= await revisions.ReadMonthAsync(period);
				List<PayrollSubmissionEmployee> evidenceRows = pendingIds.Length == 0 ? [] : await AsyncExecuter.ToListAsync(
					employees.Where(x => Enumerable.Contains(pendingIds, x.SubmissionId)).OrderBy(x => x.EmployeeId));
				var rows = evidenceRows.ToLookup(x => x.SubmissionId);
				var labels = await access.GetSubmissionLabelsAsync(selected.Select(x => x.Batch).ToList());
				if (selected.Any(x => x.Batch.StageId.HasValue)) sectionSalary ??= await access.CanAsync(actor, Permission.View);
				foreach (var (batch, roles) in selected)
				{
					var stale = batch.State == PayrollSubmission.Pending && await ReadCurrentAsync(batch, rows[batch.Id].ToList(), revision!.Value) == null;
					items.Add(await DescribeAsync(batch, roles, setting, stale, sectionSalary, labels));
				}
			}
			if (group.Count < chunkSize) break;
			cursor = group[^1];
		}
		return (items, new(total, pendingSections, pendingApprovals, hasCorrections));
	}
}
