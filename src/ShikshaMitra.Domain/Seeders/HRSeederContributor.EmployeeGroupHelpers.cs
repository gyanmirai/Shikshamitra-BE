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
	private static readonly Lazy<IReadOnlySet<string>> SeededDemoEmployeeEmails = new(
		() => BuildSuratSeedEmployeeProfiles()
			.Keys
			.ToHashSet(StringComparer.OrdinalIgnoreCase));

	private async Task<HashSet<DateOnly>> BuildSeedHolidayDateSetAsync(
		DateOnly windowStart,
		DateOnly windowEnd,
		Guid? academicYearId = null)
	{
		if (windowEnd < windowStart)
		{
			return [];
		}

		var holidays = await _holidayRepository.GetListAsync(x =>
			!academicYearId.HasValue || x.AcademicYearId == academicYearId.Value);
		var ranges = holidays
			.Select(x => new SeedHolidayDateRange(
				x.StartDate,
				x.EndDate))
			.Where(x => x.EndDate >= windowStart && x.StartDate <= windowEnd)
			.ToList();

		return BuildSeedHolidayDateSet(ranges, windowStart, windowEnd);
	}

	private async Task<Group> EnsureEmployeeRuleGroupAsync(
		AcademicYear academicYear,
		string name,
		string description,
		EmployeeRuleField field,
		string value)
	{
		var existing = await GetExistingGroupWithDetailsAsync(academicYear.Id, name);
		if (existing != null)
		{
			return existing;
		}

		var group = Group.Create(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			academicYear.Id,
			name,
			description,
			[],
			[],
			[],
			[]);
		group.AddEmployeeRule(new GroupEmployeeRule(
			GuidGenerator.Create(),
			group.Id,
			GroupSelectionType.RuleBased,
			field,
			RuleOperator.Equals,
			value));
		AddMissingEmployeeMembers(group, employeesForGroup: null);
		await _groupRepository.InsertAsync(group, autoSave: false);
		return group;
	}

	private async Task<Group> EnsureEmployeeRoleGroupAsync(
		AcademicYear academicYear,
		string name,
		string description,
		Guid roleId)
	{
		var existing = await GetExistingGroupWithDetailsAsync(academicYear.Id, name);
		if (existing != null)
		{
			return existing;
		}

		var group = Group.Create(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			academicYear.Id,
			name,
			description,
			[],
			[roleId],
			[],
			[]);
		AddMissingEmployeeMembers(group, employeesForGroup: null);
		await _groupRepository.InsertAsync(group, autoSave: false);
		return group;
	}

	private async Task<Group> EnsureManualEmployeeGroupAsync(
		AcademicYear academicYear,
		string name,
		string description,
		IEnumerable<Employee> employees)
	{
		var existing = await GetExistingGroupWithDetailsAsync(academicYear.Id, name);
		if (existing != null)
		{
			return existing;
		}

		var group = Group.Create(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			academicYear.Id,
			name,
			description,
			[],
			[],
			[],
			[]);
		foreach (var employee in employees)
		{
			group.AddMember(new GroupMember(
				GuidGenerator.Create(),
				group.Id,
				GroupMemberType.Employee,
				employee.Id,
				employee.UserId));
		}
		await _groupRepository.InsertAsync(group, autoSave: false);
		return group;
	}
}
