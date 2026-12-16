using ShikshaMitra.Groups;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Security.UserScope;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Reports;

public class HrReportPolicyScopeService(
	HrReportEmployeeQueryService employeeQueryService,
	IGroupRepository groupRepository,
	IAsyncQueryableExecuter asyncExecuter) : ITransientDependency
{
	public async Task<IQueryable<HrPolicyAssignment>> ApplyScopeAsync(
		IQueryable<HrPolicyAssignment> query,
		UserScopeContext scope)
	{
		if (HrUserScopeAccess.HasHrWideAccess(scope))
		{
			return query;
		}

		var visibleAssignmentIds = await ResolveVisibleAssignmentIdsAsync(query, scope);
		return query.Where(x => visibleAssignmentIds.Contains(x.Id));
	}

	private async Task<List<Guid>> ResolveVisibleAssignmentIdsAsync(
		IQueryable<HrPolicyAssignment> query,
		UserScopeContext scope)
	{
		var assignments = await asyncExecuter.ToListAsync(query.Select(x => new { x.Id, x.TargetType, x.TargetKey }));
		if (assignments.Count == 0) return [];
		var active = (await employeeQueryService.BuildScopedEmployeeQueryAsync(scope))
			.Where(employee => !employee.EmployeeStatusType.HasValue || employee.EmployeeStatusType == EmployeeStatusType.Active);
		var scopedEmployees = assignments.Any(x => x.TargetType == HrPolicyAssignmentTargetType.Group)
			? await asyncExecuter.ToListAsync(active)
			: null;
		var scopedEmployeeIds = scopedEmployees == null
			? (await asyncExecuter.ToListAsync(active.Select(employee => employee.Id))).ToHashSet()
			: scopedEmployees.Select(employee => employee.Id).ToHashSet();
		if (scopedEmployeeIds.Count == 0) return [];

		var visibleIds = new List<Guid>();
		var groupAssignments = new Dictionary<Guid, List<Guid>>();
		foreach (var assignment in assignments)
		{
			if (!Guid.TryParse(assignment.TargetKey, out var target)) continue;
			if (assignment.TargetType == HrPolicyAssignmentTargetType.Employee && scopedEmployeeIds.Contains(target))
				visibleIds.Add(assignment.Id);
			if (assignment.TargetType != HrPolicyAssignmentTargetType.Group) continue;

			if (!groupAssignments.TryGetValue(target, out var ids))
				groupAssignments[target] = ids = [];
			ids.Add(assignment.Id);
		}

		if (groupAssignments.Count == 0 || scopedEmployees == null) return visibleIds;
		var groupIds = groupAssignments.Keys.ToArray();
		var groups = await groupRepository.WithDetailsAsync(g => g.Members, g => g.EmployeeRules);
		foreach (var group in await asyncExecuter.ToListAsync(groups.Where(g => Enumerable.Contains(groupIds, g.Id))))
		{
			if (HrPolicyGroupMembership.ResolveEmployeeIds(group, scopedEmployees).Any(scopedEmployeeIds.Contains))
				visibleIds.AddRange(groupAssignments[group.Id]);
		}
		return visibleIds;
	}
}
