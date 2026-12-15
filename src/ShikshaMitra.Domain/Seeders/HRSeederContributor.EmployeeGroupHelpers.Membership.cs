using Volo.Abp.Domain.Repositories;
using ShikshaMitra.Common;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.Seeders;

public partial class HRSeederContributor
{
	private async Task<Group?> GetExistingGroupWithDetailsAsync(Guid academicYearId, string name)
	{
		var existing = await _groupRepository.FirstOrDefaultAsync(x =>
			x.AcademicYearId == academicYearId &&
			x.Name == name);
		return existing == null ? null : await _groupRepository.GetWithDetailsAsync(existing.Id);
	}

	private async Task<int> EnsureGroupEmployeeMembersAsync(Group group, IEnumerable<Employee> candidateEmployees)
	{
		var addedCount = AddMissingEmployeeMembers(group, candidateEmployees);
		if (addedCount == 0)
		{
			return 0;
		}

		await _groupRepository.UpdateAsync(group, autoSave: false);
		return addedCount;
	}

	private int AddMissingEmployeeMembers(Group group, IEnumerable<Employee>? employeesForGroup)
	{
		var candidates = employeesForGroup?.ToList();
		if (candidates == null)
		{
			return 0;
		}

		var hasDynamicEmployeeSelection = group.RuleBasedRoleIds.Count > 0 || group.GetRuleBasedEmployeeRules().Any();
		var matchingEmployeeIds = hasDynamicEmployeeSelection
			? HrPolicyGroupMembership.ResolveEmployeeIds(group, candidates).ToHashSet()
			: candidates.Select(employee => employee.Id).ToHashSet();
		var existingEmployeeIds = group.Members
			.Where(member => member.MemberType == GroupMemberType.Employee)
			.Select(member => member.MemberId)
			.ToHashSet();
		var addedCount = 0;

		foreach (var employee in candidates.Where(employee => matchingEmployeeIds.Contains(employee.Id)))
		{
			if (!existingEmployeeIds.Add(employee.Id))
			{
				continue;
			}

			group.AddMember(new GroupMember(
				GuidGenerator.Create(),
				group.Id,
				GroupMemberType.Employee,
				employee.Id,
				employee.UserId));
			addedCount++;
		}

		return addedCount;
	}

	internal static bool IsSeededDemoEmployeeEmail(string? email) =>
		!string.IsNullOrWhiteSpace(email) &&
		SeededDemoEmployeeEmails.Value.Contains(email);

	private static bool IsSeededDemoEmployee(Employee employee) =>
		IsSeededDemoEmployeeEmail(employee.Email);
}
