using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Common;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.HR.Policies;

public partial class HrSetupReviewApi_Tests
{
	[Fact]
	public async Task Assignment_conflicts_include_visible_staff_beyond_the_directory_sample()
	{
		var school = await SeedAsync(withStaff: true);
		using var client = As(school);
		var proposed = new CreateUpdateHrPolicyAssignmentDto();
		var role = Guid.Empty;
		await InAsync(school.TenantId, async services =>
		{
			var staff = services.GetRequiredService<IRepository<Employee, Guid>>();
			role = (await staff.GetAsync(school.ActorId)).RoleId;
			var users = Enumerable.Range(1, 100).Select(i => new IdentityUser(Guid.NewGuid(),
				$"review{i}", $"review{i}@example.test", school.TenantId)).ToList();
			await services.GetRequiredService<IIdentityUserRepository>().InsertManyAsync(users, true);
			await staff.InsertManyAsync(users.Select((u, i) =>
				HrSetupReviewTestData.Employee(u.Id, school.TenantId, role, i + 1)).ToList(), true);
			proposed = new CreateUpdateHrPolicyAssignmentDto
			{
				TargetType = "group", TargetDisplayName = "Proposed team", AcademicYearId = school.YearId,
				AttendancePolicyId = (await services.GetRequiredService<IRepository<AttendancePolicy, Guid>>().GetAsync(x => x.AcademicYearId == school.YearId)).Id,
				PayrollPolicyId = (await services.GetRequiredService<IRepository<PayrollPolicy, Guid>>().GetAsync(x => x.AcademicYearId == school.YearId)).Id,
				LeavePolicyId = (await services.GetRequiredService<ILeavePolicyRepository>().GetAsync(x => x.AcademicYearId == school.YearId)).Id,
				IsActive = true, EffectiveFrom = new DateTime(2026, 6, 1), Priority = 95, AssignmentReason = "Verify full conflict coverage"
			};
		});
		async Task<string> CreateGroupAsync(string name)
		{
			using var creation = await client.PostAsJsonAsync($"/api/groups?academicYearId={school.YearId}",
				new CreateUpdateGroupDto { Name = name, RuleBased = new() { RoleIds = [role] } }, JsonOptions);
			creation.EnsureSuccessStatusCode();
			return (await creation.Content.ReadFromJsonAsync<GroupDto>(JsonOptions))!.Id.ToString("D");
		}
		var original = await CreateGroupAsync("Existing team");
		proposed.TargetKey = await CreateGroupAsync("Proposed team");
		await InAsync(school.TenantId, async services =>
			await services.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>().InsertAsync(new HrPolicyAssignment(
				Guid.NewGuid(), school.TenantId, school.YearId, HrPolicyAssignmentTargetType.Group, original,
				"Existing team", proposed.AttendancePolicyId, proposed.PayrollPolicyId, proposed.LeavePolicyId,
				proposed.EffectiveFrom, null, true), true));
		using var preview = await client.PostAsJsonAsync("/api/hr/policy-assignments/impact-preview",
			new HrPolicyAssignmentImpactPreviewRequestDto { Action = "create", Assignment = proposed }, JsonOptions);
		preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
		var result = (await preview.Content.ReadFromJsonAsync<HrPolicyImpactPreviewDto>(JsonOptions))!;
		result.AffectedEmployeeCount.ShouldBe(101);
		result.AffectedEmployees.Count.ShouldBe(100);
		result.EffectiveAssignmentConflicts.Select(x => x.EmployeeId).Distinct().Count().ShouldBe(101);
	}

	[Fact]
	public async Task Editing_a_group_must_not_reassign_earlier_employee_policy_dates()
	{
		var school = await SeedAsync(withStaff: true);
		using var client = As(school);
		var roleId = Guid.Empty;
		await InAsync(school.TenantId, async services =>
			roleId = (await services.GetRequiredService<IRepository<Employee, Guid>>().GetAsync(school.ActorId)).RoleId);
		var input = new CreateUpdateGroupDto { Name = "Library staff", RuleBased = new() { RoleIds = [roleId] } };
		var groups = $"/api/groups?academicYearId={school.YearId}";
		using var creation = await client.PostAsJsonAsync(groups, input, JsonOptions);
		creation.StatusCode.ShouldBe(HttpStatusCode.Created, await creation.Content.ReadAsStringAsync());
		var groupId = (await creation.Content.ReadFromJsonAsync<GroupDto>(JsonOptions))!.Id;
		var assignmentId = Guid.NewGuid();
		var proposed = new CreateUpdateHrPolicyAssignmentDto();
		await InAsync(school.TenantId, async services =>
		{
			var attendance = await services.GetRequiredService<IRepository<AttendancePolicy, Guid>>().GetAsync(x => x.AcademicYearId == school.YearId);
			var payroll = await services.GetRequiredService<IRepository<PayrollPolicy, Guid>>().GetAsync(x => x.AcademicYearId == school.YearId);
			var leave = await services.GetRequiredService<ILeavePolicyRepository>().GetAsync(x => x.AcademicYearId == school.YearId);
			proposed = new CreateUpdateHrPolicyAssignmentDto
			{
				TargetType = "group", TargetKey = groupId.ToString("D"), TargetDisplayName = input.Name,
				AcademicYearId = school.YearId, AttendancePolicyId = attendance.Id, PayrollPolicyId = payroll.Id,
				IsActive = true, EffectiveFrom = new DateTime(2026, 6, 1), EffectiveTo = new DateTime(2026, 6, 30),
				LeavePolicyId = leave.Id, Priority = 95, AssignmentReason = "Check former employee coverage"
			};
			await services.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>().InsertAsync(new HrPolicyAssignment(
				assignmentId, school.TenantId, school.YearId, HrPolicyAssignmentTargetType.Group, groupId.ToString("D"),
				input.Name, attendance.Id, payroll.Id, leave.Id, new DateTime(2026, 6, 1), null, true), true);
		});
		async Task<Guid?> MatchedAsync() => (await client.GetFromJsonAsync<EffectiveEmployeePoliciesDto>(
			$"/api/hr/employees/{school.ActorId}/effective-policies?date=2026-06-01", JsonOptions))!.MatchedAssignmentId;
		(await MatchedAsync()).ShouldBe(assignmentId);
		async Task SetExcludedAsync(bool exclude)
		{
			input.ExcludedEmployeeIds = exclude ? [school.ActorId] : [];
			using var updated = await client.PutAsJsonAsync($"/api/groups/{groupId}?academicYearId={school.YearId}", input, JsonOptions);
			updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
		}
		await SetExcludedAsync(true);
		(await MatchedAsync()).ShouldBe(assignmentId);
		await SetExcludedAsync(false);
		await SetExcludedAsync(true);
		(await MatchedAsync()).ShouldBe(assignmentId);
		await InAsync(school.TenantId, async services =>
		{
			var groups = services.GetRequiredService<IGroupRepository>();
			var change = (await groups.ReadPolicyChangesAsync(school.YearId, DateOnly.MinValue, [school.ActorId])).Single();
			change.WasMember.ShouldBeTrue();
			change.GroupId.ShouldBe(groupId);
			var date = change.EffectiveFrom.ToDateTime(TimeOnly.MinValue);
			var employee = new HrPolicyImpactEmployee(school.ActorId, "EMP", null, null, roleId, null, null, null,
				new DateOnly(2026, 6, 1), date, null, null);
			var windows = await services.GetRequiredService<HrPolicyAssignmentResolver>()
				.ResolveWindowsAsync([employee], school.YearId, date.AddDays(-1), date, default);
			windows.Count.ShouldBe(2);
			windows[0].Winner!.Id.ShouldBe(assignmentId);
			windows[1].Winner.ShouldBeNull();
			windows[1].From.ShouldBe(date);
		});
		using var previewOnly = As(school);
		previewOnly.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			"HR.Policies.View,HR.Policies.PreviewImpact");
		using var restricted = await previewOnly.PostAsJsonAsync("/api/hr/policy-assignments/impact-preview",
			new HrPolicyAssignmentImpactPreviewRequestDto { Action = "update", AssignmentId = assignmentId, Assignment = proposed }, JsonOptions);
		restricted.StatusCode.ShouldBe(HttpStatusCode.OK, await restricted.Content.ReadAsStringAsync());
		var summary = (await restricted.Content.ReadFromJsonAsync<HrPolicyImpactPreviewDto>(JsonOptions))!;
		summary.AffectedEmployeeCount.ShouldBe(1);
		await InAsync(school.TenantId, async services =>
		{
			await services.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>().InsertAsync(
				new PayrollRunItemSnapshot(Guid.NewGuid(), school.TenantId, "2026-06", school.ActorId) { IsLocked = true }, true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var employee = await services.GetRequiredService<IRepository<Employee, Guid>>().GetAsync(school.ActorId);
			db.Entry(employee).Property(x => x.EmployeeStatusType).CurrentValue = EmployeeStatusType.Left;
			db.Entry(employee).Property(x => x.StatusEffectiveDate).CurrentValue = new DateOnly(2026, 7, 1);
			await db.SaveChangesAsync();
		});
		using var preview = await client.PostAsJsonAsync("/api/hr/policy-assignments/impact-preview",
			new HrPolicyAssignmentImpactPreviewRequestDto { Action = "update", AssignmentId = assignmentId, Assignment = proposed }, JsonOptions);
		preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
		var impact = (await preview.Content.ReadFromJsonAsync<HrPolicyImpactPreviewDto>(JsonOptions))!;
		impact.AffectedEmployeeCount.ShouldBe(0);
		impact.ShouldSatisfyAllConditions(
			() => summary.AffectedEmployees.ShouldBeEmpty(),
			() => summary.EffectiveAssignmentConflicts.ShouldBeEmpty(),
			() => impact.LockedPayrollMonths.Single().Label.ShouldBe("2026-06"));
		var foreign = await SeedAsync();
		await InAsync(foreign.TenantId, async services =>
			(await services.GetRequiredService<IGroupRepository>().ReadPolicyChangesAsync(school.YearId, DateOnly.MinValue))
				.ShouldBeEmpty());
	}

	[Fact]
	public async Task Editing_an_employee_must_not_backdate_membership_in_a_department_group()
	{
		var school = await SeedAsync(withStaff: true);
		using var client = As(school);
		var input = new CreateUpdateGroupDto
		{
			Name = "Library staff",
			RuleBased = new() { EmployeeFilters = [new() { Field = EmployeeRuleField.Department, Operator = RuleOperator.Equals, Value = "Library" }] }
		};
		using var creation = await client.PostAsJsonAsync($"/api/groups?academicYearId={school.YearId}", input, JsonOptions);
		creation.StatusCode.ShouldBe(HttpStatusCode.Created, await creation.Content.ReadAsStringAsync());
		var groupId = (await creation.Content.ReadFromJsonAsync<GroupDto>(JsonOptions))!.Id;
		await InAsync(school.TenantId, async services =>
		{
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var employee = await services.GetRequiredService<IRepository<Employee, Guid>>().GetAsync(school.ActorId);
			db.Entry(employee).Property(x => x.Department).CurrentValue = "Library";
			db.SaveChanges();
		});
		await InAsync(school.TenantId, async services =>
		{
			var groups = services.GetRequiredService<IGroupRepository>();
			var row = (await groups.ReadPolicyChangesAsync(school.YearId, DateOnly.MinValue, group: groupId)).Single();
			row.EmployeeId.ShouldBe(school.ActorId);
			row.WasMember.ShouldBeFalse();
			var current = await groups.GetWithDetailsAsync(groupId);
			var employee = await services.GetRequiredService<IRepository<Employee, Guid>>().GetAsync(school.ActorId);
			HrPolicyGroupMembership.MatchesEmployee(current!, employee).ShouldBeTrue();
			var history = new DatedPolicyMembership([groupId.ToString("D")], [row]);
			history.On(row.EffectiveFrom.AddDays(-1)).ShouldBeEmpty();
			history.On(row.EffectiveFrom).ShouldContain(groupId.ToString("D"));
		});
	}
}
