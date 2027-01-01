using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Page complete authorized batches and summarize their live decisions independently of command processing.</summary>
public class PayrollSubmissionHistory(
	PayrollApprovalAccess access,
	Lazy<PayrollSubmissionReader> reader,
	IRepository<PayrollSubmission, Guid> submissions,
	Lazy<IRepository<PayrollSubmissionEmployee, Guid>> submissionRows,
	PayrollAcademicYearScopeResolver academicYears,
	Lazy<IPayrollInputRevisionStore> revisions,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<List<PayrollSubmissionDto>> GetListAsync(PayrollPreviewMonthInput input) =>
		(await ReadSubmissionsAsync(input, summaryOnly: false)).Items;

	internal async Task<PayrollSubmissionSummaryDto> GetSummaryAsync(PayrollPreviewMonthInput input) =>
		(await ReadSubmissionsAsync(input, summaryOnly: true)).Summary;

	internal Task<PayrollSubmissionPageDto> GetPageAsync(PayrollSubmissionPageInput input) =>
		ReadSubmissionsAsync(input, summaryOnly: false, input);

	private async Task<PayrollSubmissionPageDto> ReadSubmissionsAsync(PayrollPreviewMonthInput input,
		bool summaryOnly, PayrollSubmissionPageInput? page = null)
	{
		var (year, month, period) = PayrollRunRules.ParseMonth(input.Month);
		var academicYear = await academicYears.ResolveAsync(input.AcademicYearId, year, month);
		var actor = access.ActorId;
		var tenant = access.TenantId;
		using var history = submissions.DisableTracking();
		var query = (await submissions.GetQueryableAsync()).Where(x => x.TenantId == tenant &&
			x.Month == period && x.AcademicYearId == academicYear);
		if (page?.SectionsOnly == true) query = query.Where(x => x.StageId != null);
		if (!await queries.AnyAsync(query)) return new([], 0, new(0, 0, 0, false), null);

		var manager = await access.CanManageAsync();
		var roleIds = manager && summaryOnly ? [] : await access.GetCurrentRoleIdsAsync(actor);
		if (!manager)
			query = query.Where(x => x.SubmitterId == actor || x.ApproverId == actor ||
				(x.ReviewerRoleId.HasValue && Enumerable.Contains(roleIds, x.ReviewerRoleId.Value)));
		var setting = manager && summaryOnly ? null : await access.ReadSettingsAsync();
		using var tracking = submissionRows.Value.DisableTracking();
		var employees = (await submissionRows.Value.GetQueryableAsync()).Where(x => x.TenantId == tenant);
		var selected = new List<(PayrollSubmission Batch, PayrollSubmissionRoles Roles)>();
		var latest = new HashSet<(Guid Cycle, Guid? Stage)>();
		var locating = page?.FocusId != null;
		var offset = page?.Offset ?? 0;
		var size = page?.Size ?? int.MaxValue;
		Guid? actionable = null, correction = null, pending = null;
		var total = 0;
		var pendingSections = 0;
		var pendingApprovals = 0;
		bool? canSubmit = null, canReview = null, canApprove = null, canFinalizeSelf = null;
		PayrollSubmission? cursor = null;
		const int chunkSize = 64;
		while (true)
		{
			var candidates = cursor == null ? query : query.Where(x => x.SubmittedAt < cursor.SubmittedAt ||
				(x.SubmittedAt == cursor.SubmittedAt && x.Id.CompareTo(cursor.Id) > 0));
			var group = await queries.ToListAsync(candidates.OrderByDescending(x => x.SubmittedAt).ThenBy(x => x.Id).Take(chunkSize));
			if (group.Count == 0) break;

			// Membership is checked before counting a batch. A partial staff scope, the actor's own
			// pay or a missing row excludes the entire submission, even for a workflow manager.
			var batchIds = group.Select(x => x.Id).ToArray();
			var members = await queries.ToListAsync(employees.Where(x => Enumerable.Contains(batchIds, x.SubmissionId))
				.Select(x => new { x.SubmissionId, x.EmployeeId }));
			var employeeIds = members.Select(x => x.EmployeeId).Distinct().ToArray();
			var covered = await access.CoveredEmployeesAsync(actor, employeeIds);
			var byBatch = members.ToLookup(x => x.SubmissionId, x => x.EmployeeId);
			var byStage = new Dictionary<Guid, HashSet<Guid>>();
			foreach (var batch in group)
			{
				// CycleId is an ABP extra property rather than a database column.
				if (page?.CycleId is { } cycle && batch.CycleId != cycle) continue;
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
						approver = academicYear.HasValue && roleIds.Contains(role) && access.IsSectionReviewer(batch, actor, setting) &&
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
				var roles = new PayrollSubmissionRoles(submitter, approver, manager);
				if (!roles.CanRead) continue;
				if (page?.LatestOnly == true && batch.CycleId is { } id && !latest.Add((id, batch.StageId))) continue;
				if (locating && total % size == 0)
				{
					selected.Clear();
					offset = total;
				}
				if (!summaryOnly && total >= offset && selected.Count < size) selected.Add((batch, roles));
				if (batch.Id == page?.FocusId) locating = false;
				total++;
				if (batch.State == PayrollSubmission.Pending)
				{
					if (batch.StageId.HasValue) pendingSections++;
					else pendingApprovals++;
					pending ??= batch.Id;
					if (roles.Approver || ((roles.Submitter || roles.Manager) && !(batch.StageId.HasValue && batch.CycleId.HasValue)))
						actionable ??= batch.Id;
				}
				if (batch.State == PayrollSubmission.Waiting && batch.ReturnedEmployeeIds.Length != 0) correction ??= batch.Id;
			}

			if (group.Count < chunkSize) break;
			cursor = group[^1];
		}
		var summary = new PayrollSubmissionSummaryDto(total, pendingSections, pendingApprovals, correction.HasValue);
		// A missing or no-longer-visible notification target must never select a different decision.
		if (locating) return new([], 0, summary, null);
		var items = await DescribeSelectedAsync(selected, employees, setting, period);
		return new(items, offset, summary, actionable ?? correction ?? pending);
	}

	private async Task<List<PayrollSubmissionDto>> DescribeSelectedAsync(
		List<(PayrollSubmission Batch, PayrollSubmissionRoles Roles)> selected,
		IQueryable<PayrollSubmissionEmployee> employees, PayrollApprovalSettings? setting, string period)
	{
		if (selected.Count == 0) return [];
		var items = new List<PayrollSubmissionDto>(selected.Count);
		var sectionSalary = selected.Any(x => x.Batch.StageId.HasValue) && await access.CanAsync(access.ActorId, Permission.View);
		var revision = selected.Any(x => x.Batch.State == PayrollSubmission.Pending)
			? await revisions.Value.ReadMonthAsync(period) : Guid.Empty;
		foreach (var group in selected.Chunk(100))
		{
			var pending = group.Where(x => x.Batch.State == PayrollSubmission.Pending).Select(x => x.Batch).ToList();
			var pendingIds = pending.Where(x => x.InputRevision == revision).Select(x => x.Id).ToArray();
			List<PayrollSubmissionEmployee> evidenceRows = pendingIds.Length == 0 ? [] : await queries.ToListAsync(
				employees.Where(x => Enumerable.Contains(pendingIds, x.SubmissionId)));
			var stale = await reader.Value.ReadStaleAsync(pending, evidenceRows, revision);
			var labels = await access.GetSubmissionLabelsAsync(group.Select(x => x.Batch).ToList());
			foreach (var (batch, roles) in group)
			{
				items.Add(await reader.Value.DescribeAsync(batch, roles, setting, stale.Contains(batch.Id), sectionSalary, labels));
			}
		}
		return items;
	}
}
