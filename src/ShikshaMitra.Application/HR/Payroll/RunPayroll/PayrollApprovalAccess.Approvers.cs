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

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollApprovalAccess
{
	internal async Task<List<PayrollApproverDto>> GetApproversAsync(string? search)
	{
		if (!await CanManageAsync()) throw new AbpAuthorizationException();
		var tenantId = TenantId;
		var term = search?.Trim().ToLowerInvariant();
		var query = (await users.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.IsActive);
		if (!string.IsNullOrEmpty(term))
			query = query.Where(x => x.UserName.ToLower().Contains(term) ||
				(x.Name != null && x.Name.ToLower().Contains(term)) || (x.Surname != null && x.Surname.ToLower().Contains(term)));
		var candidates = await queries.ToListAsync(query.OrderBy(x => x.UserName).ThenBy(x => x.Id).Take(100)
			.Select(user => new { user.Id, user.UserName, user.Name, user.Surname }));
		if (candidates.Count == 0) return [];
		return await permissionRoles.WithActiveRoleSnapshotAsync(candidates.Select(user => user.Id).ToArray(), async rolesByUser =>
		{
			await permissionDenies.LoadForCurrentUnitOfWorkAsync(rolesByUser
				.Where(pair => !pair.Value.Contains(AdminPermissionAccess.RoleName, StringComparer.OrdinalIgnoreCase))
				.Select(pair => pair.Key).ToArray());
			var matches = new List<PayrollApproverDto>();
			foreach (var user in candidates)
			{
				if (!rolesByUser.TryGetValue(user.Id, out var roleNames)) continue;
				var principal = HrReportingAccess.CreatePrincipal(user.Id, user.UserName, tenantId, roleNames);
				if (!await HasApproverGrantsAsync(principal)) continue;
				var name = $"{user.Name} {user.Surname}".Trim();
				matches.Add(new(user.Id, name.Length > 0 ? $"{name} ({user.UserName})" : user.UserName));
				if (matches.Count == 25) break;
			}
			return matches;
		});
	}

	private async Task<bool> HasApproverGrantsAsync(ClaimsPrincipal principal)
	{
		try
		{
			var grants = await permissions.IsGrantedAsync(principal, DesignatedApproverPermissions);
			return DesignatedApproverPermissions.All(permission =>
				grants.Result.TryGetValue(permission, out var result) && result == PermissionGrantResult.Granted);
		}
		catch (AbpAuthorizationException)
		{
			return false;
		}
	}
}
