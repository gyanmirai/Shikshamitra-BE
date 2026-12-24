using System;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyAppService_Tests
{
	[Fact]
	public async Task EffectiveImpact_Counts_Defaults_And_Referenced_Calendar_Without_Assignments()
	{
		using var tenant = _currentTenant.Change(Guid.NewGuid());
		var context = await CreatePolicyContextAsync();
		var employee = await CreateEmployeeAsync();
		foreach (var (type, id) in new[] { ("payroll", context.PayrollPolicy.Id),
			("attendance", context.AttendancePolicy.Id), ("work_calendar", context.WorkCalendar.Id) })
		{
			var result = await _policySafety.PreviewPolicyImpactAsync(new()
			{
				AcademicYearId = context.AcademicYearId, PolicyId = id, PolicyType = type, Action = "update"
			});
			result.AffectedAssignmentCount.ShouldBe(0);
			result.AffectedEmployeeCount.ShouldBe(1);
			result.AffectedEmployees.Single().EmployeeId.ShouldBe(employee.Id);
			result.RequiresConfirmation.ShouldBeTrue();
		}
	}

	[Fact]
	public async Task EffectiveImpact_Retains_The_Aggregate_But_Hides_Staff_After_Scope_Revocation()
	{
		using var tenant = _currentTenant.Change(Guid.NewGuid());
		var context = await CreatePolicyContextAsync();
		var employee = await CreateEmployeeAsync();
		var request = new HrPolicyImpactPreviewRequestDto
		{
			AcademicYearId = context.AcademicYearId, PolicyId = context.PayrollPolicy.Id, PolicyType = "payroll"
		};
		var before = await _policySafety.PreviewPolicyImpactAsync(request);
		before.AffectedEmployees.Single().EmployeeId.ShouldBe(employee.Id);
		await WithUnitOfWorkAsync(async () =>
		{
			var user = await HrSchoolScopeTestHelper.EnsureCurrentIdentityAsync(ServiceProvider);
			await GetRequiredService<IRepository<UserScopeAssignment, Guid>>().DeleteAsync(x => x.UserId == user, autoSave: true);
		});
		var after = await _policySafety.PreviewPolicyImpactAsync(request);
		after.AffectedEmployeeCount.ShouldBe(1);
		after.AffectedEmployees.ShouldBeEmpty();
		var ex = await Should.ThrowAsync<BusinessException>(() =>
			_impactConfirmation.EnsureConfirmedAsync(after, before.ConfirmationToken));
		ex.Code.ShouldBe(HRErrorCodes.HrPolicyImpactConfirmationInvalid);
	}

	[Fact]
	public async Task EffectiveImpact_Uses_Winners_And_Uncovered_Days_When_Replacing_Default_By_Update()
	{
		using var tenant = _currentTenant.Change(Guid.NewGuid());
		var context = await CreatePolicyContextAsync();
		var proposal = new CreateUpdatePayrollPolicyDto
		{
			AcademicYearId = context.AcademicYearId, WorkCalendarPolicyId = context.WorkCalendar.Id,
			Name = "Replacement", Status = "active", DayCalculationType = "working-days", SaturdayWorkPolicy = "full-day"
		};
		var replacement = await _payrollPolicies.CreateAsync(proposal);
		var role = await CreateUniqueRoleAsync();
		var covered = await CreateEmployeeAsync(role);
		var overridden = await CreateEmployeeAsync(role);
		// The employee helper otherwise reuses the group role, which covers the final day too.
		var partial = await CreateEmployeeAsync(await CreateUniqueRoleAsync());
		var group = await CreateRoleGroupAsync(context.AcademicYearId, role, "Impact group");
		using var unit = _unitOfWorkManager.Begin(requiresNew: true);
		var repository = GetRequiredService<IRepository<HrPolicyAssignment, Guid>>();
		async Task Assign(Guid target, HrPolicyAssignmentTargetType type, Guid payroll, DateTime? end = null) =>
			await repository.InsertAsync(new HrPolicyAssignment(Guid.NewGuid(), _currentTenant.Id, context.AcademicYearId,
				type, target.ToString("D"), "Impact", context.AttendancePolicy.Id, payroll, null, new DateTime(2026, 4, 1), end, true), true);
		await Assign(group.Id, HrPolicyAssignmentTargetType.Group, replacement.Id);
		await Assign(overridden.Id, HrPolicyAssignmentTargetType.Employee, context.PayrollPolicy.Id);
		await Assign(partial.Id, HrPolicyAssignmentTargetType.Employee, replacement.Id, new DateTime(2027, 3, 30));
		var edit = await _policySafety.PreviewPolicyImpactAsync(new()
		{
			AcademicYearId = context.AcademicYearId, PolicyId = replacement.Id, PolicyType = "payroll", Action = "update"
		});
		edit.AffectedEmployees.Select(x => x.EmployeeId).ShouldBe(new[] { covered.Id, partial.Id }, ignoreOrder: true);
		proposal.IsDefault = true;
		var change = await _policySafety.PreviewPolicyImpactAsync(new()
		{
			AcademicYearId = context.AcademicYearId, PolicyId = replacement.Id, PolicyType = "payroll",
			Action = "update", PayrollPolicy = proposal
		});
		change.Warnings.ShouldContain(x => x.Code == HRErrorCodes.DefaultPolicyWillBeReplaced);
		change.AffectedEmployees.Single().EmployeeId.ShouldBe(partial.Id);
		var snapshots = GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>();
		foreach (var id in new[] { partial.Id, overridden.Id })
			await snapshots.InsertAsync(new PayrollRunItemSnapshot(Guid.NewGuid(), _currentTenant.Id, "2027-03", id)
			{
				PayrollPolicyId = context.PayrollPolicy.Id, IsLocked = true
			}, autoSave: true);
		var blocked = await _policySafety.PreviewPolicyImpactAsync(new()
		{
			AcademicYearId = context.AcademicYearId, PolicyId = replacement.Id, PolicyType = "payroll", Action = "set-default"
		});
		blocked.LockedPayrollMonths.Single().Count.ShouldBe(1);
		blocked.BlockingWarnings.ShouldContain(x => x.Code == HRErrorCodes.LockedPayrollImpact);
		await unit.CompleteAsync();
	}

	[Theory]
	[InlineData("create-default")]
	[InlineData("set-default")]
	[InlineData("update")]
	public async Task FirstDefault_Reports_Only_Unassigned_Staff_During_Initial_Setup(string action)
	{
		using var tenant = _currentTenant.Change(Guid.NewGuid());
		var year = await CreateAcademicYearAsync();
		var calendar = await CreateWorkCalendarAsync(year, "Initial setup");
		var employee = await CreateEmployeeAsync();
		var proposal = new CreateUpdatePayrollPolicyDto
		{
			AcademicYearId = year, WorkCalendarPolicyId = calendar.Id, Name = "First payroll",
			Status = "active", DayCalculationType = "working-days", SaturdayWorkPolicy = "full-day"
		};
		var candidate = action == "create-default" ? null : await _payrollPolicies.CreateAsync(proposal);
		proposal.IsDefault = true;
		var impact = await _policySafety.PreviewPolicyImpactAsync(new()
		{
			AcademicYearId = year, PolicyType = "payroll", PolicyId = candidate?.Id, Action = action,
			PayrollPolicy = action == "set-default" ? null : proposal
		});
		impact.AffectedEmployeeCount.ShouldBe(1);
		impact.AffectedEmployees.Single().EmployeeId.ShouldBe(employee.Id);
		impact.AffectedAssignmentCount.ShouldBe(0);
		impact.Warnings.ShouldNotContain(x => x.Code == HRErrorCodes.DefaultPolicyWillBeReplaced);
		impact.RequiresConfirmation.ShouldBeFalse();
		var saved = action switch
		{
			"create-default" => await _payrollPolicies.CreateAsync(proposal),
			"set-default" => await _payrollPolicies.SetDefaultAsync(candidate!.Id),
			_ => await _payrollPolicies.UpdateAsync(candidate!.Id, proposal)
		};
		saved.IsDefault.ShouldBeTrue();
	}
}
