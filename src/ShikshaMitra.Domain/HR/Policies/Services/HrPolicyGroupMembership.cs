using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.HR.Policies;

public static class HrPolicyGroupMembership
{
	public static bool MatchesEmployee(Group group, IEmployeeGroupCandidate employee) =>
		BuildMatcher(group)(employee);

	public static Func<IEmployeeGroupCandidate, bool> BuildMatcher(Group group)
	{
		var excluded = group.GetExcludedEmployeeIds().ToHashSet();
		var direct = group.Members.Where(x => x.MemberType == GroupMemberType.Employee)
			.Select(x => x.MemberId).ToHashSet();
		var roles = group.RuleBasedRoleIds.ToHashSet();
		var clauses = AudienceRuleLogic.SplitOrGroups(group.GetRuleBasedEmployeeRules(), rule => rule.Conjunction);
		return employee => !excluded.Contains(employee.Id) &&
			(direct.Contains(employee.Id) ||
				(roles.Count > 0 || clauses.Count > 0) &&
				(roles.Count == 0 || roles.Contains(employee.RoleId)) &&
				(clauses.Count == 0 || clauses.Any(clause => clause.All(rule => MatchesRule(employee, rule)))));
	}

	public static List<Guid> ResolveEmployeeIds(Group group, IReadOnlyList<Employee> employees)
	{
		var excluded = group.GetExcludedEmployeeIds().ToHashSet();
		var ids = new HashSet<Guid>(group.Members
			.Where(member => member.MemberType == GroupMemberType.Employee && !excluded.Contains(member.MemberId))
			.Select(member => member.MemberId));

		foreach (var employee in employees.Where(BuildMatcher(group)))
		{
			ids.Add(employee.Id);
		}

		return ids.ToList();
	}

	private static bool MatchesRule(IEmployeeGroupCandidate employee, GroupEmployeeRule rule)
	{
		var value = GetRuleValue(employee, rule.Field);
		if (value == null)
		{
			return rule.Operator == RuleOperator.NotEquals;
		}

		return MatchesOperator(value, rule.Operator, rule.Value);
	}

	private static string? GetRuleValue(IEmployeeGroupCandidate employee, EmployeeRuleField field) => field switch
	{
		EmployeeRuleField.Department => employee.Department,
		EmployeeRuleField.Role => employee.RoleId.ToString("D"),
		EmployeeRuleField.EmploymentType => employee.EmployeeGroup?.ToString(),
		EmployeeRuleField.Name => employee.EmployeeName,
		EmployeeRuleField.Gender => employee.GenderType.ToString(),
		_ => null
	};

	private static bool MatchesOperator(string actual, RuleOperator ruleOperator, string expected)
	{
		var normalizedActual = actual.Trim();
		var normalizedExpected = (expected ?? string.Empty).Trim();

		return ruleOperator switch
		{
			RuleOperator.Equals => EqualsIgnoreCase(normalizedActual, normalizedExpected),
			RuleOperator.NotEquals => !EqualsIgnoreCase(normalizedActual, normalizedExpected),
			RuleOperator.Contains => normalizedActual.Contains(normalizedExpected, StringComparison.OrdinalIgnoreCase),
			RuleOperator.StartsWith => normalizedActual.StartsWith(normalizedExpected, StringComparison.OrdinalIgnoreCase),
			RuleOperator.EndsWith => normalizedActual.EndsWith(normalizedExpected, StringComparison.OrdinalIgnoreCase),
			RuleOperator.In => normalizedExpected
				.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Any(candidate => EqualsIgnoreCase(normalizedActual, candidate)),
			RuleOperator.GreaterThan => Compare(normalizedActual, normalizedExpected) > 0,
			RuleOperator.LessThan => Compare(normalizedActual, normalizedExpected) < 0,
			RuleOperator.GreaterOrEqual => Compare(normalizedActual, normalizedExpected) >= 0,
			RuleOperator.LessOrEqual => Compare(normalizedActual, normalizedExpected) <= 0,
			_ => false
		};
	}

	private static bool EqualsIgnoreCase(string left, string right) =>
		string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

	private static int Compare(string left, string right) =>
		string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
}
