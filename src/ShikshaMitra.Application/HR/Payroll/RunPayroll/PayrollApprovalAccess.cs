using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollApprovalAccess(IRepository<PayrollApprovalSettings, Guid> settings,
	IRepository<IdentityUser, Guid> users,
	PayrollScopedEmployeeResolver staff, IUserScopeService scopes, HrReportingAccess principals,
	IPermissionChecker permissions, IAsyncQueryableExecuter queries, ICurrentTenant tenant,
	ICurrentUser currentUser, PayrollSectionScope sections, AdminPermissionAccess permissionRoles,
	IUserPermissionDenyStore permissionDenies) : ITransientDependency
{
	private static readonly string[] ApproverPermissions = [Permission.View, Permission.Lock];
	// The designated approver also completes payslip corrections, which cannot be opened without payslip access.
	private static readonly string[] DesignatedApproverPermissions = [.. ApproverPermissions,
		ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.View];

	internal Guid TenantId => tenant.Id ?? throw new AbpAuthorizationException();
	internal Guid ActorId => currentUser.Id ?? throw new AbpAuthorizationException();

	internal async Task<PayrollApprovalSettings?> ReadSettingsAsync()
	{
		// Resolved outside the query so a host caller is denied instead of failing query translation.
		var tenantId = TenantId;
		return await settings.FindAsync(x => x.TenantId == tenantId);
	}

	// An untracked read before the payroll fence cannot hide a setting that changes before the lock is held.
	internal async Task<PayrollApprovalSettings?> PeekSettingsAsync()
	{
		using (settings.DisableTracking()) return await ReadSettingsAsync();
	}

	internal async Task EnsureLegacyIssuanceAsync()
	{
		if ((await ReadSettingsAsync())?.Mode is not (null or PayrollApprovalSettings.Legacy))
			throw new BusinessException("PAYROLL_SUBMISSION_REQUIRED");
	}

	internal IReadOnlyList<PayrollSectionRouteDto> SectionRoutes(PayrollApprovalSettings? setting) =>
		setting?.SectionRoutesJson is { } json ? JsonSerializer.Deserialize<PayrollSectionRouteDto[]>(json) ?? [] : [];

	internal Task<PayrollSectionOptionDto[]> GetReviewSectionsAsync(Guid[] ids) => sections.GetReviewSectionsAsync(ids);

	internal Task<Guid[]> GetCurrentRoleIdsAsync(Guid userId) => sections.GetRoleIdsAsync(userId);

	internal Task<Dictionary<Guid, Guid>> ResolveSectionRoutesAsync(IReadOnlyCollection<Guid> employeeIds,
		Guid? academicYearId, IReadOnlyList<PayrollSectionRouteDto> routes,
		IReadOnlyDictionary<Guid, Guid>? assignments = null, IReadOnlySet<Guid>? nonTeaching = null) =>
		sections.ResolveRoutesAsync(employeeIds, academicYearId, routes, assignments, nonTeaching);

	internal Task<(string? StageName, string? RoleName)> GetSectionRouteNamesAsync(Guid stageId, Guid roleId) =>
		sections.GetRouteNamesAsync(stageId, roleId);

	internal Task<PayrollSubmissionLabels> GetSubmissionLabelsAsync(IReadOnlyList<PayrollSubmission> batches) =>
		sections.GetLabelsAsync(batches);

	internal Task<string?> GetSectionReviewerNameAsync(Guid userId) => sections.GetUserNameAsync(userId);

	internal async Task<HashSet<Guid>> CoveredSectionEmployeesAsync(Guid userId, Guid stageId, Guid? academicYearId, Guid[] ids)
	{
		var stage = await sections.FindStageAsync(stageId);
		return stage != null && stage.AcademicYearId == academicYearId
			? await sections.CoveredEmployeesAsync(userId, stage, ids)
			: [];
	}

	internal async Task<bool> CoversSectionAsync(Guid userId, Guid stageId, Guid? academicYearId,
		IReadOnlyCollection<Guid> employeeIds)
	{
		var stage = await sections.FindStageAsync(stageId);
		return stage != null && stage.AcademicYearId == academicYearId &&
			await sections.CoversAsync(userId, stage, employeeIds);
	}

	internal async Task<bool> CanSectionReviewAsync(Guid userId, Guid stageId, Guid roleId, Guid? academicYearId,
		IReadOnlyCollection<Guid> employeeIds)
	{
		if (!academicYearId.HasValue || employeeIds.Count == 0) return false;
		var stage = await sections.FindStageAsync(stageId);
		if (stage == null || stage.AcademicYearId != academicYearId) return false;
		return await queries.AnyAsync((await sections.GetRoleMembersAsync(roleId)).Where(user => user.Id == userId)) &&
			await CanReviewSectionAsync(userId, stage, employeeIds);
	}

	internal async Task<bool> HasSectionReviewerAsync(Guid stageId, Guid roleId, Guid? academicYearId,
		IReadOnlyCollection<Guid> employeeIds, Guid? finalApprover = null)
	{
		if (!academicYearId.HasValue || employeeIds.Count == 0) return false;
		var stage = await sections.FindStageAsync(stageId);
		if (stage == null || stage.AcademicYearId != academicYearId) return false;
		var submitter = ActorId;
		var ids = await queries.ToListAsync((await sections.GetRoleMembersAsync(roleId))
			.Where(user => user.Id != submitter).Select(user => user.Id));
		foreach (var id in ids)
			if (id != finalApprover && await CanReviewSectionAsync(id, stage, employeeIds)) return true;
		return false;
	}

	internal async Task<List<PayrollApproverDto>> GetSectionReviewersAsync(Guid stageId, Guid roleId)
	{
		if (!await CanManageAsync()) throw new AbpAuthorizationException();
		var stage = await sections.FindStageAsync(stageId) ?? throw new BusinessException("PAYROLL_SECTION_ROUTE_INVALID");
		var members = await sections.GetRoleMembersAsync(roleId);
		return await EligibleCandidatesAsync(members.OrderBy(user => user.UserName).ThenBy(user => user.Id), stage);
	}

	internal async Task<bool> HasSectionReviewPermissionAsync(Guid userId) =>
		await CanAsync(userId, Permission.ReviewSection) || await CanAsync(userId, Permission.View, Permission.Add);

	private async Task<bool> CanReviewSectionAsync(Guid userId, HrMediumStageScope stage, IReadOnlyCollection<Guid> employeeIds) =>
		await HasSectionReviewPermissionAsync(userId) && await sections.CoversAsync(userId, stage, employeeIds);

	internal Task<bool> CanManageAsync()
	{
		var actor = ActorId;
		var school = TenantId;
		return permissionRoles.WithActiveRoleSnapshotAsync([actor], async roles =>
		{
			if (!roles.TryGetValue(actor, out var names)) return false;
			var principal = HrReportingAccess.CreatePrincipal(actor, currentUser.UserName ?? string.Empty, school, names);
			if (!await HasGrantsAsync(principal, [Permission.View, Permission.ManageWorkflow])) return false;
			var scope = await scopes.GetUserScopeAsync(actor);
			return scope.TenantId == school && HrUserScopeAccess.HasHrWideAccess(scope);
		});
	}

	internal async Task<bool> CanManageAsync(Guid userId)
	{
		if (!await CanAsync(userId, Permission.View, Permission.ManageWorkflow)) return false;
		var scope = await scopes.GetUserScopeAsync(userId);
		return scope.TenantId == TenantId && HrUserScopeAccess.HasHrWideAccess(scope);
	}

	internal async Task<bool> CanAsync(Guid userId, params string[] grants)
	{
		try
		{
			var principal = await principals.PrincipalAsync(userId);
			foreach (var grant in grants)
				if (!await permissions.IsGrantedAsync(principal, grant)) return false;
			return true;
		}
		catch (AbpAuthorizationException)
		{
			return false;
		}
	}

	internal async Task<HashSet<Guid>> CoveredEmployeesAsync(Guid userId, IReadOnlyCollection<Guid> ids)
	{
		if (ids.Count == 0) return [];
		try
		{
			var visible = await staff.GetEmployeeQueryForUserAsync(userId);
			return (await queries.ToListAsync(visible.Where(x => x.UserId != userId && ids.Contains(x.Id))
				.Select(x => x.Id))).ToHashSet();
		}
		catch (AbpAuthorizationException)
		{
			return [];
		}
	}

	internal async Task<bool> CoversAsync(Guid userId, IReadOnlyCollection<Guid> ids)
	{
		if (ids.Count == 0) return false;
		try
		{
			var visible = await staff.GetEmployeeQueryForUserAsync(userId);
			// An approver or submitter must cover every employee independently, even in self-finalization mode.
			return await queries.CountAsync(visible.Where(x => x.UserId != userId && ids.Contains(x.Id))) == ids.Count;
		}
		catch (AbpAuthorizationException)
		{
			return false;
		}
	}

	internal Task<bool> CanApproveAsync(Guid userId, bool selfFinalize) =>
		selfFinalize
			? CanAsync(userId, Permission.View, Permission.Add, Permission.Submit, Permission.Lock)
			: CanAsync(userId, ApproverPermissions);

	internal Task<bool> CanBeDesignatedApproverAsync(Guid userId) => CanAsync(userId, DesignatedApproverPermissions);

	internal static bool MatchesRoute(PayrollSubmission batch, PayrollApprovalSettings? setting) =>
		setting != null && (batch.SelfFinalization
			? setting.AllowSelfFinalization && batch.ApproverId == batch.SubmitterId
			: (setting.ApproverId == batch.ApproverId || setting.AlternateApproverId == batch.ApproverId) && batch.ApproverId != batch.SubmitterId);
}
