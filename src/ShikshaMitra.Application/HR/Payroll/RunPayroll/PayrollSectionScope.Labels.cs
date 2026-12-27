using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSectionScope
{
	public async Task<(string? StageName, string? RoleName)> GetRouteNamesAsync(Guid stageId, Guid roleId) =>
		((await stages.FindAsync(stage => stage.Id == stageId && stage.TenantId == tenant.Id))?.Name,
			(await roles.FindAsync(role => role.Id == roleId && role.TenantId == tenant.Id))?.Name);

	internal async Task<PayrollSubmissionLabels> GetLabelsAsync(IReadOnlyList<PayrollSubmission> batches)
	{
		var stageIds = batches.Where(x => x.StageId.HasValue).Select(x => x.StageId!.Value).Distinct().ToArray();
		var roleIds = batches.Where(x => x.ReviewerRoleId.HasValue).Select(x => x.ReviewerRoleId!.Value).Distinct().ToArray();
		var userIds = batches.Where(x => x.ResolvedByUserId.HasValue).Select(x => x.ResolvedByUserId!.Value).Distinct().ToArray();
		var stageRows = stageIds.Length == 0 ? [] : await queries.ToListAsync((await stages.GetQueryableAsync())
			.Where(x => x.TenantId == tenant.Id && Enumerable.Contains(stageIds, x.Id)).Select(x => new { x.Id, x.Name }));
		var roleRows = roleIds.Length == 0 ? [] : await queries.ToListAsync((await roles.GetQueryableAsync())
			.Where(x => x.TenantId == tenant.Id && Enumerable.Contains(roleIds, x.Id)).Select(x => new { x.Id, x.Name }));
		return new(stageRows.ToDictionary(x => x.Id, x => x.Name),
			roleRows.ToDictionary(x => x.Id, x => x.Name), await GetUserNamesAsync(userIds));
	}

	public async Task<string?> GetUserNameAsync(Guid userId) =>
		(await GetUserNamesAsync([userId])).GetValueOrDefault(userId);

	internal async Task<Dictionary<Guid, string>> GetUserNamesAsync(Guid[] userIds)
	{
		if (userIds.Length == 0) return [];
		var accounts = await queries.ToListAsync((await users.GetQueryableAsync())
			.Where(user => user.TenantId == tenant.Id && Enumerable.Contains(userIds, user.Id))
			.Select(user => new { user.Id, user.Name, user.Surname, user.UserName }));
		return accounts.ToDictionary(user => user.Id, user =>
		{
			var fullName = $"{user.Name} {user.Surname}".Trim();
			return fullName.Length > 0 ? fullName : user.UserName;
		});
	}
}

internal sealed record PayrollSubmissionLabels(Dictionary<Guid, string> Stages,
	Dictionary<Guid, string> Roles, Dictionary<Guid, string> Users);
