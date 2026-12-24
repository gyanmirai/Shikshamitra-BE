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

public partial class PayrollSubmissionWorkflow
{
	internal async Task<List<PayrollSubmissionDto>> GetListAsync(PayrollPreviewMonthInput input)
	{
		var (year, month, period) = PayrollRunRules.ParseMonth(input.Month);
		var academicYear = await academicYears.ResolveAsync(input.AcademicYearId, year, month);
		var actor = access.ActorId;
		var roleIds = await access.GetCurrentRoleIdsAsync(actor);
		var manager = await access.CanManageAsync();
		var setting = await access.ReadSettingsAsync();
		var revision = await revisions.ReadMonthAsync(period);
		var query = (await submissions.GetQueryableAsync()).Where(x => x.Month == period && x.AcademicYearId == academicYear &&
			(manager || x.SubmitterId == actor || x.ApproverId == actor ||
				(x.ReviewerRoleId.HasValue && Enumerable.Contains(roleIds, x.ReviewerRoleId.Value))));
		var visible = new List<PayrollSubmissionDto>();
		foreach (var batch in await AsyncExecuter.ToListAsync(query.OrderByDescending(x => x.SubmittedAt).ThenBy(x => x.Id)))
		{
			var rows = await ReadRowsAsync(batch);
			var roles = await ReadRolesAsync(batch, setting, rows);
			if (!roles.CanRead) continue;
			var stale = batch.State == PayrollSubmission.Pending && await ReadCurrentAsync(batch, rows, revision) == null;
			visible.Add(await DescribeAsync(batch, roles, setting, stale));
		}
		return visible;
	}

	internal async Task<PayrollSubmissionDetailDto> GetAsync(Guid id)
	{
		var batch = await GetBatchAsync(id);
		var rows = await ReadRowsAsync(batch);
		var setting = await access.ReadSettingsAsync();
		var roles = await ReadRolesAsync(batch, setting, rows);
		if (!roles.CanRead) throw new AbpAuthorizationException();
		var stale = batch.State == PayrollSubmission.Pending && await ReadCurrentAsync(batch, rows, await revisions.ReadMonthAsync(batch.Month)) == null;
		var previewIds = rows.Select(x => x.PreviewEmployeeId).ToList();
		var saved = await AsyncExecuter.ToListAsync((await previewRows.GetQueryableAsync()).Where(x => previewIds.Contains(x.Id))
			.OrderBy(x => x.EmployeeName).ThenBy(x => x.EmployeeId));
		var items = saved.Select(x => JsonSerializer.Deserialize<RunPayrollItem>(x.ItemJson)!).ToList();
		return new(await DescribeAsync(batch, roles, setting, stale), items);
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

	private async Task<PayrollSubmission> GetBatchAsync(Guid id) =>
		await submissions.FindAsync(x => x.Id == id && x.TenantId == access.TenantId)
			?? throw new BusinessException("PAYROLL_SUBMISSION_NOT_FOUND");

	private async Task<List<PayrollSubmissionEmployee>> ReadRowsAsync(PayrollSubmission batch) =>
		await AsyncExecuter.ToListAsync((await submissionRows.GetQueryableAsync())
			.Where(x => x.SubmissionId == batch.Id).OrderBy(x => x.EmployeeId));

	private async Task<List<PayrollEmployeeClaim>> ReadClaimsAsync(string period, IReadOnlyCollection<Guid> ids) =>
		await AsyncExecuter.ToListAsync((await claims.GetQueryableAsync()).Where(x => x.Month == period && ids.Contains(x.EmployeeId)));

	private async Task<List<PayrollVerifiedRow>?> ReadCurrentAsync(PayrollSubmission batch, List<PayrollSubmissionEmployee> rows, Guid revision)
	{
		if (batch.InputRevision != revision || rows.Count != batch.StaffCount) return null;
		var verified = await evidence.ReadCurrentAsync(access.TenantId, batch.SourceRunId, revision, batch.Month, batch.AcademicYearId,
			rows.Select(x => x.EmployeeId).ToList());
		return verified != null && rows.Zip(verified).All(pair => evidence.Matches(pair.First, pair.Second)) ? verified : null;
	}

	private async Task<SubmissionRoles> ReadRolesAsync(PayrollSubmission batch, PayrollApprovalSettings? setting, List<PayrollSubmissionEmployee> rows)
	{
		var actor = access.ActorId;
		var ids = rows.Select(x => x.EmployeeId).ToList();
		if (rows.Count != batch.StaffCount || !await access.CoversAsync(actor, ids))
			return new(false, false, false);
		var submitter = actor == batch.SubmitterId && await access.CanAsync(actor, Permission.View, Permission.Submit);
		var manager = await access.CanManageAsync();
		if (batch.StageId is { } stageId && batch.ReviewerRoleId is { } roleId)
		{
			var reviewer = actor != batch.SubmitterId && setting?.Mode == PayrollApprovalSettings.SectionReview &&
				access.SectionRoutes(setting).Any(route => route.StageId == stageId && route.RoleId == roleId) &&
				await access.CanSectionReviewAsync(actor, stageId, roleId, batch.AcademicYearId, ids);
			return new(submitter && await access.CoversSectionAsync(actor, stageId, batch.AcademicYearId, ids),
				reviewer, manager);
		}
		var approver = actor == batch.ApproverId && PayrollApprovalAccess.MatchesRoute(batch, setting) &&
			await access.CanApproveAsync(actor, batch.SelfFinalization);
		return new(submitter, approver, manager);
	}

	private async Task<PayrollSubmissionDto> DescribeAsync(PayrollSubmission batch, SubmissionRoles roles,
		PayrollApprovalSettings? setting, bool stale)
	{
		var actions = new List<string>();
		if (batch.State == PayrollSubmission.Pending)
		{
			if (roles.Submitter || roles.Manager)
			{
				actions.Add("withdraw");
				if (stale) actions.Add("return-stale");
			}
			if (roles.Approver)
			{
				actions.Add("return");
				if (batch.StageId.HasValue && setting?.Mode == PayrollApprovalSettings.SectionReview) actions.Add("review");
				if (!batch.StageId.HasValue && setting?.Mode == PayrollApprovalSettings.Active) actions.Add("finalize");
			}
		}
		var (stageName, roleName) = batch.StageId is { } stageId && batch.ReviewerRoleId is { } roleId
			? await access.GetSectionRouteNamesAsync(stageId, roleId) : (null, null);
		var resolvedByName = batch.ResolvedByUserId is { } userId
			? await access.GetSectionReviewerNameAsync(userId) : null;
		return new(batch.Id, batch.Month, batch.State, batch.Version, batch.StaffCount, batch.NetPay, batch.SubmitterId,
			batch.ApproverId, batch.SelfFinalization, batch.SubmittedAt, batch.ResolvedAt, batch.ReasonCode, stale, actions.ToArray(),
			batch.StageId, batch.ReviewerRoleId, stageName, roleName, batch.ResolvedByUserId, batch.ResolutionReason, resolvedByName);
	}

	private sealed record SubmissionRoles(bool Submitter, bool Approver, bool Manager)
	{
		internal bool CanRead => Submitter || Approver || Manager;
	}
}
