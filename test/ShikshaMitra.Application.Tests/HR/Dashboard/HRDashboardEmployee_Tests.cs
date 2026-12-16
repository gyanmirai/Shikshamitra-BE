using System;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using Volo.Abp.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Policies;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Dashboard;

public class HRDashboardEmployee_Tests
{
	[Fact]
	public void Dashboard_Projection_Should_Respect_Group_Rules_And_Membership_Year()
	{
		var year = Guid.NewGuid();
		var role = Guid.NewGuid();
		var employee = new DashboardEmployee(Guid.NewGuid(), "TEST", "First", "Middle", "Last", role,
			"Science", EmployeeGroupType.Teaching, GenderType.Female, null, DateTime.UtcNow, null, null);
		var group = Group.Create(Guid.NewGuid(), Guid.NewGuid(), year, "Teaching", null, [], [role], [], []);
		Rule(EmployeeRuleField.Name, "First Last");
		Rule(EmployeeRuleField.EmploymentType, "Teaching");
		Rule(EmployeeRuleField.Role, role.ToString("D"));
		Rule(EmployeeRuleField.Gender, "Female");
		Rule(EmployeeRuleField.Department, "Science");

		var excluded = employee with { Id = Guid.NewGuid(), Department = "Other" };
		var memberships = AttendanceCaptureModeReadLookup.BuildGroupKeysByEmployeeYear(
			[employee, excluded], new() { [year] = [group], [Guid.NewGuid()] = [] });

		memberships.Count.ShouldBe(1);
		memberships[(employee.Id, year)].ShouldContain(group.Id.ToString("D"));
		HRDashboardOperationalStaffReader.StaffName(employee).ShouldBe("First Middle Last");

		void Rule(EmployeeRuleField field, string value) =>
			group.AddEmployeeRule(new GroupEmployeeRule(Guid.NewGuid(), group.Id,
				GroupSelectionType.RuleBased, field, RuleOperator.Equals, value));
	}

	[Fact]
	public void Index_Should_Prefer_Effective_Employee_Then_Rank_Only_Applicable_Groups()
	{
		var tenant = Guid.NewGuid();
		var year = Guid.NewGuid();
		var employee = Guid.NewGuid();
		var date = new DateOnly(2026, 10, 13);
		var start = date.ToDateTime(TimeOnly.MinValue);
		var first = Guid.NewGuid();
		var second = Guid.NewGuid();
		var winner = Assignment(first, 6, -1);
		var tied = Assignment(second, 6, -1);
		var direct = new HrPolicyAssignment(Guid.NewGuid(), tenant, year,
			HrPolicyAssignmentTargetType.Employee, employee.ToString("D"), null,
			Guid.NewGuid(), Guid.NewGuid(), null, start, start, true, priority: -1);
		var index = new AttendanceAssignmentIndex(
			[direct, Assignment(first, 6, -2), Assignment(first, 5, 0), Assignment(Guid.NewGuid(), 100, 0),
				Assignment(second, 99, 0, Guid.NewGuid()), tied, winner],
			new() { [(employee, year)] = [first.ToString("D"), second.ToString("D")] });

		var expected = winner.Id.CompareTo(tied.Id) < 0 ? winner : tied;
		index.Select(employee, year, date).ShouldBeSameAs(direct);
		index.Select(employee, year, date.AddDays(1)).ShouldBeSameAs(expected);
		index.Select(employee, year, date.AddDays(-1)).ShouldBeSameAs(expected);
		index.Select(employee, Guid.NewGuid(), date).ShouldBeNull();
		index.Select(Guid.NewGuid(), year, date).ShouldBeNull();

		HrPolicyAssignment Assignment(Guid target, int priority, int days, Guid? otherYear = null) =>
			new(Guid.NewGuid(), tenant, otherYear ?? year, HrPolicyAssignmentTargetType.Group,
				target.ToString("D"), null, Guid.NewGuid(), Guid.NewGuid(), null,
				start.AddDays(days), null, true, priority);
	}
}

public class HRDashboardQuery_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	[Fact]
	public void Employee_Projection_Should_Keep_Tenant_Filters_Without_Owned_Personal_Records()
	{
		using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql("Host=127.0.0.1;Port=1;Database=translation_only;Username=translation_only;Timeout=1").Options)
		{
			LazyServiceProvider = GetRequiredService<IAbpLazyServiceProvider>()
		};
		var sql = db.Set<Employee>().Select(DashboardEmployee.Projection).ToQueryString();
		sql.ShouldContain("TenantId");
		sql.ShouldContain("IsDeleted");
		sql.ShouldContain("StatusEffectiveDate");
		sql.ShouldContain("RoleId");
		foreach (var field in new[] { "EmployeeDocuments", "WorkExperiences", "AdharNo", "PanNo", "BankDetails", "Email", "MobileNo" })
			sql.ShouldNotContain(field);
	}
}
