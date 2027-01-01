using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Security.Permissions;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollApprovalAccess
{
	internal bool IsSectionReviewer(PayrollSubmission batch, Guid actor, PayrollApprovalSettings? setting) =>
		actor != batch.SubmitterId && actor != batch.FinalReviewerId &&
		setting?.Mode is PayrollApprovalSettings.SectionReview or PayrollApprovalSettings.Combined or PayrollApprovalSettings.CombinedPaused &&
		SectionRoutes(setting).Any(route => route.StageId == batch.StageId && route.RoleId == batch.ReviewerRoleId);

	internal async Task<List<PayrollApproverDto>> GetApproversAsync(string? search)
	{
		if (!await CanManageAsync()) throw new AbpAuthorizationException();
		var tenantId = TenantId;
		var term = search?.Trim().ToLowerInvariant();
		var query = (await users.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.IsActive);
		if (!string.IsNullOrEmpty(term))
			query = query.Where(x => x.UserName.ToLower().Contains(term) ||
				(x.Name != null && x.Name.ToLower().Contains(term)) || (x.Surname != null && x.Surname.ToLower().Contains(term)));
		return await EligibleCandidatesAsync(query.OrderBy(x => x.UserName).ThenBy(x => x.Id).Take(100), null);
	}

	private async Task<List<PayrollApproverDto>> EligibleCandidatesAsync(IQueryable<IdentityUser> query, HrMediumStageScope? stage)
	{
		var tenantId = TenantId;
		var candidates = await queries.ToListAsync(query
			.Select(user => new { user.Id, user.UserName, user.Name, user.Surname }));
		if (candidates.Count == 0) return [];
		var ids = candidates.Select(user => user.Id).ToArray();
		return await permissionRoles.WithActiveRoleSnapshotAsync(ids, async rolesByUser =>
		{
			// One stage is shared by every member. Resolve the reporting tree once for the candidate set.
			var coverage = stage == null ? null : await scopes.GetUserScopesAsync(ids);
			await permissionDenies.LoadForCurrentUnitOfWorkAsync(rolesByUser
				.Where(pair => !pair.Value.Contains(AdminPermissionAccess.RoleName, StringComparer.OrdinalIgnoreCase))
				.Select(pair => pair.Key).ToArray());
			var matches = new List<PayrollApproverDto>();
			foreach (var user in candidates)
			{
				if (!rolesByUser.TryGetValue(user.Id, out var roleNames)) continue;
				var principal = HrReportingAccess.CreatePrincipal(user.Id, user.UserName, tenantId, roleNames);
				if (stage != null)
				{
					if (!coverage!.TryGetValue(user.Id, out var scope) || scope.TenantId != tenantId ||
						!HrUserScopeAccess.CanAccessStage(scope, stage) || !await HasReviewerGrantsAsync(principal)) continue;
				}
				else if (!await HasGrantsAsync(principal, DesignatedApproverPermissions)) continue;
				var name = $"{user.Name} {user.Surname}".Trim();
				matches.Add(new(user.Id, name.Length > 0 ? $"{name} ({user.UserName})" : user.UserName));
				if (stage == null && matches.Count == 25) break;
			}
			return matches;
		});
	}

	private static readonly string[] ReviewerPermissions = [Permission.ReviewSection, Permission.View, Permission.Add];

	private async Task<bool> HasReviewerGrantsAsync(ClaimsPrincipal principal)
	{
		try
		{
			var grants = await permissions.IsGrantedAsync(principal, ReviewerPermissions);
			bool Granted(string permission) => grants.Result.TryGetValue(permission, out var result) && result == PermissionGrantResult.Granted;
			return Granted(Permission.ReviewSection) || (Granted(Permission.View) && Granted(Permission.Add));
		}
		catch (AbpAuthorizationException)
		{
			return false;
		}
	}

	private async Task<bool> HasGrantsAsync(ClaimsPrincipal principal, string[] required)
	{
		try
		{
			var grants = await permissions.IsGrantedAsync(principal, required);
			return required.All(permission =>
				grants.Result.TryGetValue(permission, out var result) && result == PermissionGrantResult.Granted);
		}
		catch (AbpAuthorizationException)
		{
			return false;
		}
	}
}
