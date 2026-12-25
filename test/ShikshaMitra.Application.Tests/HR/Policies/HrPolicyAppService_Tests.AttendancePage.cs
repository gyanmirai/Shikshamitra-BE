using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Settings;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyAppService_Tests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Attendance_page_infers_year_and_loads_the_same_defaults_calendars_and_leave_rules(bool separateCalendars)
	{
		var context = await CreatePolicyContextAsync();
		var employee = await CreateEmployeeAsync();
		var calendar = separateCalendars
			? await CreateWorkCalendarAsync(context.AcademicYearId, "Payroll")
			: context.WorkCalendar;
		if (separateCalendars)
		{
			var repository = GetRequiredService<IRepository<PayrollPolicy, Guid>>();
			var payroll = await repository.GetAsync(context.PayrollPolicy.Id);
			payroll.Update(calendar.Id, payroll.Name, HrPolicyStatus.Active, true, DayCalculationType.WorkingDays,
				null, [], SaturdayWorkPolicy.FullDay, []);
			await repository.UpdateAsync(payroll, autoSave: true);
		}

		var page = await ResolveAttendancePageAsync(employee.Id);
		var detailed = await ResolvePolicyIdsAsync(employee.Id, page.Date, context.AcademicYearId);
		page.AcademicYearId.ShouldBe(context.AcademicYearId);
		page.PolicySource.ShouldBe("default");
		page.PayrollPolicy.Id.ShouldBe(detailed.PayrollPolicyId);
		page.AttendancePolicy.Id.ShouldBe(detailed.AttendancePolicyId);
		page.PayrollWorkCalendarPolicy.Id.ShouldBe(calendar.Id);
		page.AttendanceWorkCalendarPolicy.Id.ShouldBe(context.WorkCalendar.Id);
		page.LeavePolicy!.Id.ShouldBe(detailed.LeavePolicyId!.Value);
		page.LeavePolicy.Rules.Select(x => x.Id).Order().ShouldBe(context.LeavePolicy.Rules.Select(x => x.Id).Order());
	}

	[Theory]
	[InlineData(0)]
	[InlineData(3)]
	public async Task Attendance_page_preserves_exact_default_error_counts(int count)
	{
		var context = await CreatePolicyContextAsync();
		var employee = await CreateEmployeeAsync();
		var repository = GetRequiredService<IRepository<PayrollPolicy, Guid>>();
		if (count == 0)
		{
			var payroll = await repository.GetAsync(context.PayrollPolicy.Id);
			payroll.SetDefault(false);
			await repository.UpdateAsync(payroll, autoSave: true);
		}
		for (var i = 1; i < count; i++)
			await repository.InsertAsync(new PayrollPolicy(Guid.NewGuid(), _currentTenant.Id, context.AcademicYearId,
				context.WorkCalendar.Id, $"Duplicate {i}", HrPolicyStatus.Active, true, DayCalculationType.WorkingDays,
				null, [], SaturdayWorkPolicy.FullDay, []), autoSave: true);

		var error = await Should.ThrowAsync<BusinessException>(() => ResolveAttendancePageAsync(employee.Id));
		error.Code.ShouldBe(HRErrorCodes.DefaultPayrollPolicyRequired);
		error.Data["defaultCount"].ShouldBe(count);
	}

	[Fact]
	public async Task Attendance_page_still_rejects_an_inactive_shared_calendar()
	{
		var context = await CreatePolicyContextAsync();
		var employee = await CreateEmployeeAsync();
		await MarkWorkCalendarDraftAsync(context.WorkCalendar.Id);
		var error = await Should.ThrowAsync<BusinessException>(() => ResolveAttendancePageAsync(employee.Id));
		error.Code.ShouldBe(HRErrorCodes.WorkCalendarPolicyMustBeActive);
	}

	private async Task<HrResolvedPolicies> ResolveAttendancePageAsync(Guid employeeId)
	{
		using var unit = _unitOfWorkManager.Begin(requiresNew: true);
		var staff = await GetRequiredService<IRepository<Employee, Guid>>().GetAsync(employeeId);
		var resolver = GetRequiredService<HrPolicyResolver>();
		using var page = resolver.BeginReadBatch([staff], restrictAssignmentsToPage: true);
		var result = await resolver.ResolveAsync(employeeId, new DateTime(2026, 5, 15), includeSteps: false);
		await unit.CompleteAsync();
		return result;
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Attendance_page_matches_detailed_resolution_as_dated_overrides_start_and_expire(bool inferYear)
	{
		var context = await CreatePolicyContextAsync();
		var employee = await CreateEmployeeAsync(await CreateUniqueRoleAsync());
		var group = await CreateRoleGroupAsync(context.AcademicYearId, employee.RoleId, "Attendance group");
		await CreateAssignmentWithImpactTokenAsync(BuildAssignment(context, "group", group.Id.ToString(),
			effectiveFrom: new DateTime(2026, 5, 1), effectiveTo: new DateTime(2026, 6, 30)));
		await CreateAssignmentWithImpactTokenAsync(BuildAssignment(context, "employee", employee.Id.ToString(),
			effectiveFrom: new DateTime(2026, 6, 1), effectiveTo: new DateTime(2026, 7, 31)));

		using var unit = _unitOfWorkManager.Begin(requiresNew: true);
		var staff = await GetRequiredService<IRepository<Employee, Guid>>().GetAsync(employee.Id);
		var resolver = GetRequiredService<HrPolicyResolver>();
		using var page = resolver.BeginReadBatch([staff], restrictAssignmentsToPage: true);
		var expected = new[] { "default", "group", "employee", "employee", "default" };
		var writer = GetRequiredService<TakeAttendanceEntryWriter>();
		for (var index = 0; index < expected.Length; index++)
		{
			var date = new DateTime(2026, 4 + index, 1);
			var attendance = await resolver.ResolveAsync(staff.Id, date, inferYear ? null : context.AcademicYearId, includeSteps: false);
			var detailed = await resolver.ResolveAsync(staff.Id, date, context.AcademicYearId);
			attendance.AcademicYearId.ShouldBe(context.AcademicYearId);
			attendance.PolicySource.ShouldBe(expected[index]);
			(attendance.Assignment?.Id).ShouldBe(detailed.Assignment?.Id);
			attendance.ResolutionSteps.ShouldBeEmpty();
			detailed.ResolutionSteps.ShouldNotBeEmpty();

			// Device posting infers the year and resolves group rules from a projected employee.
			if (!inferYear) continue;
			var loaded = await writer.LoadLockedDeviceDayAsync([staff.Id], DateOnly.FromDateTime(date));
			using var day = loaded.Day;
			var snapshot = day.Employees[staff.Id];
			snapshot.ShouldBeOfType<AttendanceEmployeeSnapshot>();
			snapshot.EmployeeName.ShouldBe(staff.EmployeeName);
			snapshot.UserId.ShouldBe(staff.UserId);
			var posted = await day.Policies(staff.Id);
			posted.PolicySource.ShouldBe(expected[index]);
			(posted.Assignment?.Id).ShouldBe(detailed.Assignment?.Id);
		}
		await unit.CompleteAsync();
	}
}
