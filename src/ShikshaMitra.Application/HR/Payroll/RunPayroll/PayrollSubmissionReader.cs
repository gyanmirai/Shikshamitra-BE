using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Reads present-day access and evidence without constructing the payroll write pipeline.</summary>
public class PayrollSubmissionReader(
	PayrollApprovalAccess access,
	PayrollSubmissionEvidence evidence,
	IPayrollInputRevisionStore revisions,
	IRepository<PayrollSubmission, Guid> submissions,
	IRepository<PayrollSubmissionEmployee, Guid> submissionRows,
	IRepository<PayrollPreviewEmployee, Guid> previewRows,
	PayrollUndecidedLeaveReader leave,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<PayrollSubmissionDetailDto> GetAsync(Guid id)
	{
		var detail = await GetStaffPageAsync(id, null);
		return new(detail.Submission, detail.Items);
	}

	internal async Task<PayrollSubmissionStaffPageDto> GetStaffPageAsync(Guid id, PayrollSubmissionStaffInput? page)
	{
		var batch = await GetBatchAsync(id);
		using var tracking = submissionRows.DisableTracking();
		var rows = await ReadRowsAsync(batch);
		var setting = await access.ReadSettingsAsync();
		var roles = await ReadRolesAsync(batch, setting, rows);
		if (!roles.CanRead) throw new AbpAuthorizationException();
		var stale = batch.State == PayrollSubmission.Pending &&
			(await ReadStaleAsync([batch], rows, await revisions.ReadMonthAsync(batch.Month))).Contains(batch.Id);
		var previewIds = rows.Select(x => x.PreviewEmployeeId).ToList();
		var description = await DescribeAsync(batch, roles, setting, stale);
		if (page?.Sort == "netPay" && !description.SalaryVisible) throw new AbpAuthorizationException();

		// Keep the full membership, actor and evidence checks above independent of display criteria.
		var source = (await previewRows.GetQueryableAsync()).Where(x => x.TenantId == batch.TenantId &&
			x.RunId == batch.SourceRunId && previewIds.Contains(x.Id));
		var search = page?.Search?.Trim().ToLowerInvariant();
		if (!string.IsNullOrEmpty(search))
			source = source.Where(x => x.EmployeeName.ToLower().Contains(search) || x.EmployeeCode.ToLower().Contains(search));
		var ordered = (page?.Sort, page?.Descending) switch
		{
			("payableDays", true) => source.OrderByDescending(x => x.PayableDays),
			("payableDays", false) => source.OrderBy(x => x.PayableDays),
			("netPay", true) => source.OrderByDescending(x => x.NetPay),
			("netPay", false) => source.OrderBy(x => x.NetPay),
			(_, true) => source.OrderByDescending(x => x.EmployeeName),
			_ => source.OrderBy(x => x.EmployeeName)
		};
		var total = page == null ? batch.StaffCount : await queries.CountAsync(source);
		if (string.IsNullOrEmpty(search) && total != batch.StaffCount) throw new AbpAuthorizationException();
		IQueryable<PayrollPreviewEmployee> selected = ordered.ThenBy(x => x.EmployeeId);
		if (page != null) selected = selected.Skip(page.Offset).Take(page.Size);
		var saved = await queries.ToListAsync(selected.Select(x => x.ItemJson));
		var items = saved.Select(json => JsonSerializer.Deserialize<RunPayrollItem>(json)!)
			.Select(row => description.SalaryVisible ? row : AttendanceOnly(row)).ToList();
		var members = rows.Select(row => row.EmployeeId).ToHashSet();
		if (items.Any(item => !members.Remove(item.EmployeeId))) throw new AbpAuthorizationException();
		if (batch.GetProperty<string>("StaffSections") is { } routing)
		{
			var assignments = JsonSerializer.Deserialize<Dictionary<Guid, Guid>>(routing)!;
			var sectionIds = items.Select(item => assignments.GetValueOrDefault(item.EmployeeId))
				.Where(stage => stage != Guid.Empty).Distinct().ToArray();
			var names = (await access.GetReviewSectionsAsync(sectionIds)).ToDictionary(stage => stage.Id, stage => stage.Name);
			foreach (var item in items)
			{
				if (!assignments.TryGetValue(item.EmployeeId, out var stage) || stage == Guid.Empty) continue;
				item.ReviewSectionId = stage;
				item.ReviewSectionName = names.GetValueOrDefault(stage);
			}
		}
		return new(description, items, total);
	}

	internal async Task<List<PayrollUndecidedLeaveDto>> GetUndecidedLeaveAsync(Guid id)
	{
		var batch = await GetBatchAsync(id);
		var rows = await ReadRowsAsync(batch);
		var roles = await ReadRolesAsync(batch, await access.ReadSettingsAsync(), rows);
		if (!roles.CanRead) throw new AbpAuthorizationException();
		var previewIds = rows.Select(x => x.PreviewEmployeeId).ToList();
		return await leave.ReadAsync(batch.Month, (await previewRows.GetQueryableAsync()).Where(x => previewIds.Contains(x.Id)));
	}

	internal async Task<(string Month, List<PayrollVerifiedRow> Rows)> ReadPendingForExportAsync(Guid id, int version)
	{
		var batch = await GetBatchAsync(id);
		var rows = await ReadRowsAsync(batch);
		var roles = await ReadRolesAsync(batch, await access.ReadSettingsAsync(), rows);
		if (!roles.CanRead) throw new AbpAuthorizationException();
		if (batch.State != PayrollSubmission.Pending || batch.Version != version)
			throw new BusinessException("PAYROLL_REVIEW_SHEET_EXPIRED");
		var verified = await ReadCurrentAsync(batch, rows, await revisions.LockMonthAsync(batch.Month))
			?? throw new BusinessException("PAYROLL_REVIEW_SHEET_EXPIRED");
		return (batch.Month, verified);
	}

	private static RunPayrollItem AttendanceOnly(RunPayrollItem row) => new()
	{
		EmployeeId = row.EmployeeId, EmployeeName = row.EmployeeName, EmployeeIdentifier = row.EmployeeIdentifier,
		PayableDays = row.PayableDays, PresentDays = row.PresentDays, HalfWorkingDays = row.HalfWorkingDays,
		TotalWorkingDays = row.TotalWorkingDays, LeaveUnitsByTypeJson = row.LeaveUnitsByTypeJson
	};

	internal async Task<PayrollSubmission> GetBatchAsync(Guid id) =>
		await submissions.FindAsync(x => x.Id == id && x.TenantId == access.TenantId)
			?? throw new BusinessException("PAYROLL_SUBMISSION_NOT_FOUND");

	internal async Task<List<PayrollSubmissionEmployee>> ReadRowsAsync(PayrollSubmission batch) =>
		await queries.ToListAsync((await submissionRows.GetQueryableAsync())
			.Where(x => x.SubmissionId == batch.Id).OrderBy(x => x.EmployeeId));

	internal Task<HashSet<Guid>> ReadStaleAsync(IEnumerable<PayrollSubmission> batches, IEnumerable<PayrollSubmissionEmployee> rows,
		Guid revision, List<PayrollReturnStaffDto>? roster = null) =>
		evidence.ReadStaleAsync(access.TenantId, batches, rows, revision, roster);

	internal async Task<List<PayrollVerifiedRow>?> ReadCurrentAsync(PayrollSubmission batch, List<PayrollSubmissionEmployee> rows, Guid revision)
	{
		if (batch.InputRevision != revision || rows.Count != batch.StaffCount) return null;
		var verified = await evidence.ReadCurrentAsync(access.TenantId, batch.SourceRunId, revision, batch.Month, batch.AcademicYearId,
			rows.Select(x => x.EmployeeId).ToList());
		return verified != null && rows.Zip(verified).All(pair => evidence.Matches(pair.First, pair.Second)) ? verified : null;
	}

	internal async Task<PayrollSubmissionRoles> ReadRolesAsync(PayrollSubmission batch, PayrollApprovalSettings? setting, List<PayrollSubmissionEmployee> rows)
	{
		var actor = access.ActorId;
		var ids = rows.Select(x => x.EmployeeId).ToList();
		if (rows.Count != batch.StaffCount || !await access.CoversAsync(actor, ids))
			return new(false, false, false);
		var submitter = actor == batch.SubmitterId && await access.CanAsync(actor, Permission.View, Permission.Submit);
		var manager = await access.CanManageAsync();
		if (batch.StageId is { } stageId && batch.ReviewerRoleId is { } roleId)
		{
			var reviewer = IsSectionReviewer(batch, actor, setting) &&
				await access.CanSectionReviewAsync(actor, stageId, roleId, batch.AcademicYearId, ids);
			return new(submitter && await access.CoversSectionAsync(actor, stageId, batch.AcademicYearId, ids),
				reviewer, manager);
		}
		var approver = actor == batch.ApproverId && PayrollApprovalAccess.MatchesRoute(batch, setting) &&
			await access.CanApproveAsync(actor, batch.SelfFinalization);
		return new(submitter, approver, manager);
	}

	internal bool IsSectionReviewer(PayrollSubmission batch, Guid actor, PayrollApprovalSettings? setting) =>
		actor != batch.SubmitterId && actor != batch.FinalReviewerId &&
		setting?.Mode is PayrollApprovalSettings.SectionReview or PayrollApprovalSettings.Combined or PayrollApprovalSettings.CombinedPaused &&
		access.SectionRoutes(setting).Any(route => route.StageId == batch.StageId && route.RoleId == batch.ReviewerRoleId);

	internal async Task<PayrollSubmissionDto> DescribeAsync(PayrollSubmission batch, PayrollSubmissionRoles roles,
		PayrollApprovalSettings? setting, bool stale, bool? sectionSalaryAccess = null, PayrollSubmissionLabels? labels = null)
	{
		var actions = new List<string>();
		if (batch.State == PayrollSubmission.Pending)
		{
			if ((roles.Submitter || roles.Manager) && !(batch.StageId.HasValue && batch.CycleId.HasValue))
			{
				actions.Add("withdraw");
				if (stale) actions.Add("return-stale");
			}
			if (roles.Approver)
			{
				actions.Add("return");
				if (batch.StageId.HasValue && setting?.Mode is PayrollApprovalSettings.SectionReview or PayrollApprovalSettings.Combined) actions.Add("review");
				if (!batch.StageId.HasValue && setting?.Mode is PayrollApprovalSettings.Active or PayrollApprovalSettings.Combined) actions.Add("finalize");
			}
		}
		if (batch.State == PayrollSubmission.Waiting && (roles.Submitter || roles.Manager)) actions.Add("withdraw");
		var salaryVisible = !batch.StageId.HasValue || (sectionSalaryAccess ?? await access.CanAsync(access.ActorId, Permission.View));
		var (stageName, roleName) = batch.StageId is { } stageId && batch.ReviewerRoleId is { } roleId
			? labels == null ? await access.GetSectionRouteNamesAsync(stageId, roleId)
				: (labels.Stages.GetValueOrDefault(stageId), labels.Roles.GetValueOrDefault(roleId))
			: (null, null);
		var resolvedByName = batch.ResolvedByUserId is { } userId
			? labels == null ? await access.GetSectionReviewerNameAsync(userId) : labels.Users.GetValueOrDefault(userId)
			: null;
		return new(batch.Id, batch.Month, batch.State, batch.Version, batch.StaffCount, salaryVisible ? batch.NetPay : 0m, batch.SubmitterId,
			batch.ApproverId, batch.SelfFinalization, batch.SubmittedAt, batch.ResolvedAt, batch.ReasonCode, stale, actions.ToArray(),
			batch.StageId, batch.ReviewerRoleId, stageName, roleName, batch.ResolvedByUserId, batch.ResolutionReason, resolvedByName,
			salaryVisible, batch.CycleId, batch.CycleId.HasValue ? batch.ReturnedEmployeeIds : null);
	}
}

internal sealed record PayrollSubmissionRoles(bool Submitter, bool Approver, bool Manager)
{
	internal bool CanRead => Submitter || Approver || Manager;
}
