using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp;

namespace ShikshaMitra.HR.Policies;

public class HrPolicyAssignmentEmployeePreviewResolver(
	IRepository<Employee, Guid> employeeRepository,
	IGroupRepository groupRepository,
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	internal async Task<AffectedEmployeePreview> ResolveAsync(
		HrPolicyAssignmentTargetType targetType,
		string targetKey, Guid year, DateTime from, DateTime? to)
	{
		var employees = await employeeRepository.GetQueryableAsync();
		if (await asyncExecuter.CountAsync(employees) > 500000) throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
		if (!Guid.TryParse(targetKey, out var targetId)) return AffectedEmployeePreview.Empty;

		HashSet<Guid> ids;
		var histories = new Dictionary<Guid, DatedPolicyMembership>();
		if (targetType == HrPolicyAssignmentTargetType.Group)
		{
			ids = await ResolveGroupEmployeesAsync(employees, targetId);
			var changes = await groupRepository.ReadPolicyChangesAsync(year, DateOnly.FromDateTime(from), group: targetId);
			foreach (var employee in (changes ?? []).GroupBy(x => x.EmployeeId))
			{
				var membership = new DatedPolicyMembership(ids.Contains(employee.Key) ? [targetKey] : [], employee);
				histories.Add(employee.Key, membership);
				if (membership.Includes(targetKey, from, to)) ids.Add(employee.Key);
				else ids.Remove(employee.Key);
			}
		}
		else if (targetType == HrPolicyAssignmentTargetType.Employee) ids = [targetId];
		else return AffectedEmployeePreview.Empty;

		// Retain former employees for historical payroll checks. Only active staff count in the live preview.
		var active = await asyncExecuter.ToListAsync(employees.Where(e => ids.Contains(e.Id) &&
				(!e.EmployeeStatusType.HasValue || e.EmployeeStatusType == EmployeeStatusType.Active))
			.Select(e => e.Id));
		return new(active, ids, targetKey, histories);
	}

	private async Task<HashSet<Guid>> ResolveGroupEmployeesAsync(IQueryable<Employee> employees, Guid groupId)
	{
		var group = await groupRepository.GetWithDetailsAsync(groupId);
		if (group == null) return [];

		var direct = group.Members.Where(m => m.MemberType == GroupMemberType.Employee)
			.Select(m => m.MemberId).ToHashSet();
		var hasRules = group.GetRuleBasedEmployeeRules().Any();
		if (group.RuleBasedRoleIds.Count > 0)
			employees = employees.Where(e => direct.Contains(e.Id) || group.RuleBasedRoleIds.Contains(e.RoleId));
		else if (!hasRules)
			employees = employees.Where(e => direct.Contains(e.Id));

		if (!hasRules)
		{
			var excluded = group.GetExcludedEmployeeIds().ToHashSet();
			var matched = await asyncExecuter.ToListAsync(employees.Select(e => e.Id));
			return matched.Where(id => !excluded.Contains(id)).ToHashSet();
		}
		var matches = HrPolicyGroupMembership.BuildMatcher(group);
		var candidates = await asyncExecuter.ToListAsync(employees.Select(e =>
			new HrPolicyImpactEmployee(e.Id, e.EmployeeCode, e.FirstName, e.LastName,
				e.RoleId, e.Department, e.EmployeeGroup, e.GenderType, e.DateOfJoining, e.CreationTime,
				e.EmployeeStatusType, e.StatusEffectiveDate)));
		return candidates.Where(e => matches(e)).Select(e => e.Id).ToHashSet();
	}
}
