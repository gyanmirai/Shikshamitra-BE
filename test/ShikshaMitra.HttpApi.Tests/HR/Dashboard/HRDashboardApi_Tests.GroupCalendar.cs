using System;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Dashboard;

public partial class HRDashboardApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Attendance_Dashboard_Should_Match_The_Register_Calendar_For_A_Group_With_Alternative_Rules()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var marker = $"OrGroup{Guid.NewGuid():N}";
		var holiday = SeededAttendanceCalendar.WorkingDay;
		var joined = holiday.AddDays(-15).ToDateTime(TimeOnly.MinValue);
		// One person matches each rule and nobody matches both. A department each keeps their counts apart.
		var byDepartment = await AddStaffAsync("A");
		var byName = await AddStaffAsync("B");
		var outside = await AddStaffAsync("C");
		await AssignCalendarAsync(await CreateGroupAsync());

		foreach (var date in new[] { holiday, holiday.AddDays(1) })
		{
			var register = (await Client.GetFromJsonAsync<AttendanceRegisterResponse>(
				$"/api/hr/attendance/register?search={marker}&startDate={date:yyyy-MM-dd}&endDate={date:yyyy-MM-dd}", JsonOptions))!;
			var dashboard = (await Client.GetFromJsonAsync<HRAttendanceDashboardDto>($"{BaseUrl}/attendance?date={date:yyyy-MM-dd}", JsonOptions))!;
			foreach (var (id, department) in new[] { byDepartment, byName, outside })
			{
				var row = register.Items.Single(x => x.EmployeeId == id);
				var day = dashboard.Groups.ShouldNotBeNull().Single(x => x.Name == department);
				(day.StaffCount, day.NotScheduled, day.NotMarked).ShouldBe(row.IsHoliday ? (1, 1, 0) : (1, 0, 1), $"{department} {date}");
				if (date == holiday) row.HolidayName.ShouldBe(id == outside.Id ? null : marker);
			}
		}

		async Task<(Guid Id, string Department)> AddStaffAsync(string letter)
		{
			var staff = await EmployeeTestHelper.CreateEmployeeAsync(Client, marker + letter, dateOfJoining: joined, department: letter + marker);
			await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, staff.Id);
			return (staff.Id, letter + marker);
		}

		async Task<Guid> CreateGroupAsync()
		{
			var yearId = await InSchoolAsync(async services => (await ReadYearAsync(services)).Id);
			using var response = await Client.PostAsJsonAsync($"/api/groups?academicYearId={yearId}", new CreateUpdateGroupDto
			{
				Name = marker,
				RuleBased = new()
				{
					EmployeeFilters =
					[
						new() { Field = EmployeeRuleField.Department, Operator = RuleOperator.Equals, Value = byDepartment.Department },
						new() { Field = EmployeeRuleField.Name, Operator = RuleOperator.Contains, Value = marker + "B", Conjunction = RuleConjunction.Or }
					]
				}
			}, JsonOptions);
			response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
			return (await response.Content.ReadFromJsonAsync<GroupDto>(JsonOptions))!.Id;
		}

		// The group's own calendar is closed on a day when the school's default calendar is open.
		// Its payroll uses the same calendar, because the register keeps a day open while payroll still schedules it.
		Task<Guid> AssignCalendarAsync(Guid groupId) => InSchoolAsync(async services =>
		{
			var tenantId = services.GetRequiredService<ICurrentTenant>().Id;
			var year = await ReadYearAsync(services);
			var calendar = new WorkCalendarPolicy(Guid.NewGuid(), tenantId, year.Id, marker, HrPolicyStatus.Active,
				year.StartDate, year.EndDate, AttendanceWeeklyOffPattern.Sunday, [], WorkCalendarHolidaySyncMode.LinkedWithOverrides);
			await services.GetRequiredService<IRepository<WorkCalendarPolicy, Guid>>().InsertAsync(calendar);
			await services.GetRequiredService<IRepository<WorkCalendarHoliday, Guid>>().InsertAsync(new WorkCalendarHoliday(
				Guid.NewGuid(), tenantId, year.Id, calendar.Id, holiday, null, marker, WorkCalendarHolidaySource.Manual, null, true, null));
			var policy = new AttendancePolicy(Guid.NewGuid(), tenantId, year.Id, calendar.Id, marker,
				HrPolicyStatus.Active, false, AttendanceCaptureMode.ManualStatus, 75, 50, 0,
				AttendanceMissingPunchBehavior.RequiresReview, true, 0, 0, AttendancePenaltyType.None, 0,
				false, 0, false, null, null, AttendanceHolidayWorkBehavior.CompOff, true);
			await services.GetRequiredService<IRepository<AttendancePolicy, Guid>>().InsertAsync(policy);
			var payroll = new PayrollPolicy(Guid.NewGuid(), tenantId, year.Id, calendar.Id, marker, HrPolicyStatus.Active, false,
				DayCalculationType.WorkingDays, null, [], SaturdayWorkPolicy.FullDay, []);
			await services.GetRequiredService<IRepository<PayrollPolicy, Guid>>().InsertAsync(payroll);
			await services.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>().InsertAsync(new HrPolicyAssignment(
				Guid.NewGuid(), tenantId, year.Id, HrPolicyAssignmentTargetType.Group, groupId.ToString("D"), marker,
				policy.Id, payroll.Id, null, joined, null, true, priority: 100));
			return policy.Id;
		});

		Task<AcademicYear> ReadYearAsync(IServiceProvider services)
		{
			var day = holiday.ToDateTime(TimeOnly.MinValue);
			return services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(x => x.StartDate <= day && x.EndDate >= day);
		}

		async Task<T> InSchoolAsync<T>(Func<IServiceProvider, Task<T>> run)
		{
			using var scope = Factory.Services.CreateScope();
			using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var result = await run(scope.ServiceProvider);
			await unit.CompleteAsync();
			return result;
		}
	}
}
