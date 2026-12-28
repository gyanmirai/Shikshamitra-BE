using System;
using ShikshaMitra.Common;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Policies;

public class HrPolicyGroupMembership_Tests
{
    [Fact]
    public void Mixed_Rules_Preserve_And_Precedence_And_Outer_Constraints()
    {
        var roleId = Guid.NewGuid();
        var group = Group.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Policy group", null);
        group.SetRuleBasedRoleIds([roleId]);

        // Materialized child collections need not be returned in insertion order.
        group.AddEmployeeRule(new GroupEmployeeRule(Guid.NewGuid(), group.Id, GroupSelectionType.RuleBased,
            EmployeeRuleField.Department, RuleOperator.Equals, "Finance", RuleConjunction.And, 2));
        group.AddEmployeeRule(new GroupEmployeeRule(Guid.NewGuid(), group.Id, GroupSelectionType.RuleBased,
            EmployeeRuleField.Name, RuleOperator.StartsWith, "V", RuleConjunction.And, 0));
        group.AddEmployeeRule(new GroupEmployeeRule(Guid.NewGuid(), group.Id, GroupSelectionType.RuleBased,
            EmployeeRuleField.Name, RuleOperator.StartsWith, "R", RuleConjunction.Or, 1));

        var first = new Candidate(Guid.NewGuid(), roleId, "Academic", "Varun");
        var second = new Candidate(Guid.NewGuid(), roleId, "Finance", "Ravi");
        var third = new Candidate(Guid.NewGuid(), roleId, "Academic", "Ravi");

        HrPolicyGroupMembership.MatchesEmployee(group, first).ShouldBeTrue();
        HrPolicyGroupMembership.MatchesEmployee(group, second).ShouldBeTrue();
        HrPolicyGroupMembership.MatchesEmployee(group, third).ShouldBeFalse();
        HrPolicyGroupMembership.MatchesEmployee(group, first with { RoleId = Guid.NewGuid() }).ShouldBeFalse();

        group.SetAudienceExclusions(null, [first.Id]);
        HrPolicyGroupMembership.MatchesEmployee(group, first).ShouldBeFalse();
    }

    private sealed record Candidate(Guid Id, Guid RoleId, string? Department, string EmployeeName)
        : IEmployeeGroupCandidate
    {
        public EmployeeGroupType? EmployeeGroup => null;
        public GenderType? GenderType => null;
    }
}
