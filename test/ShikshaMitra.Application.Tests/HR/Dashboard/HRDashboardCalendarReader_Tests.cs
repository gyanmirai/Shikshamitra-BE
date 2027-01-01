using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.HR.Dashboard;

public class HRDashboardCalendarReader_Tests
{
	[Fact]
	public async Task Only_effective_group_targets_are_loaded_and_membership_is_still_required()
	{
		var tenant = Guid.NewGuid();
		var day = new DateOnly(2026, 10, 13);
		var start = day.ToDateTime(TimeOnly.MinValue);
		var year = new AcademicYear(Guid.NewGuid(), tenant, "2026", start.AddDays(-30), start.AddDays(30));
		var calendar = new WorkCalendarPolicy(Guid.NewGuid(), tenant, year.Id, "Staff calendar", HrPolicyStatus.Active,
			year.StartDate, year.EndDate, AttendanceWeeklyOffPattern.SaturdaySunday, [], WorkCalendarHolidaySyncMode.LinkedWithOverrides);
		var policy = new AttendancePolicy(Guid.NewGuid(), tenant, year.Id, calendar.Id, "Attendance",
			HrPolicyStatus.Active, false, AttendanceCaptureMode.ManualStatus, 80, 50, 0,
			AttendanceMissingPunchBehavior.RequiresReview, true, 0, 0, AttendancePenaltyType.None, 0,
			false, 0, false, null, null, AttendanceHolidayWorkBehavior.CompOff, true);
		var employee = new DashboardEmployee(Guid.NewGuid(), "TEST", "First", null, "Last", Guid.NewGuid(),
			null, null, null, null, start, null, null);
		var other = employee with { Id = Guid.NewGuid(), RoleId = Guid.NewGuid() };
		var group = Group.Create(Guid.NewGuid(), tenant, year.Id, "Teaching", null, [], [employee.RoleId], [], []);
		var groups = Substitute.For<IGroupRepository>();
		groups.GetListForStaffMatchingAsync(year.Id, Arg.Is<Guid[]>(ids => ids.Length == 1 && ids[0] == group.Id))
			.Returns(new List<Group> { group });
		var assignments = new List<HrPolicyAssignment> { Assignment(Guid.NewGuid(), start.AddDays(25)) };
		var reader = new HRDashboardCalendarReader(Repository(year), Repository(assignments), Repository(policy),
			Dashboard([], calendar), HolidayResolver(calendar),
			new StaffHolidayReader(null!, null!, null!), groups, new AsyncQueryableExecuter([]));

		var before = await reader.ReadAsync([employee, other], [day]);
		before.Find(employee.Id, day).ShouldBe(default);
		before.Find(other.Id, day).ShouldBe(default);
		await groups.DidNotReceiveWithAnyArgs().GetListForStaffMatchingAsync(default, default!);

		assignments.Add(Assignment(group.Id, start));
		var result = await reader.ReadAsync([employee, other], [day]);
		result.Find(employee.Id, day).ShouldBe(new(true, AttendanceCaptureMode.ManualStatus));
		result.Find(other.Id, day).ShouldBe(default);

		HrPolicyAssignment Assignment(Guid target, DateTime from) =>
			new(Guid.NewGuid(), tenant, year.Id, HrPolicyAssignmentTargetType.Group,
				target.ToString("D"), null, policy.Id, Guid.NewGuid(), null, from, null, true, 1);
	}

	[Theory]
	[InlineData(WorkCalendarHolidaySyncMode.LinkedWithOverrides, false, false)]
	[InlineData(WorkCalendarHolidaySyncMode.LinkedWithOverrides, true, true)]
	[InlineData(WorkCalendarHolidaySyncMode.Snapshot, false, true)]
	public async Task A_school_holiday_is_a_day_off_only_for_linked_calendars_that_keep_it(
		WorkCalendarHolidaySyncMode mode, bool removed, bool working)
	{
		var tenant = Guid.NewGuid();
		var day = new DateOnly(2026, 10, 13);
		var start = day.ToDateTime(TimeOnly.MinValue);
		var year = new AcademicYear(Guid.NewGuid(), tenant, "2026", start.AddDays(-30), start.AddDays(30));
		var calendar = new WorkCalendarPolicy(Guid.NewGuid(), tenant, year.Id, "Staff calendar", HrPolicyStatus.Active,
			year.StartDate, year.EndDate, AttendanceWeeklyOffPattern.SaturdaySunday, [], mode);
		var policy = new AttendancePolicy(Guid.NewGuid(), tenant, year.Id, calendar.Id, "Attendance",
			HrPolicyStatus.Active, true, AttendanceCaptureMode.ManualStatus, 80, 50, 0,
			AttendanceMissingPunchBehavior.RequiresReview, true, 0, 0, AttendancePenaltyType.None, 0,
			false, 0, false, null, null, AttendanceHolidayWorkBehavior.CompOff, true);
		var employee = new DashboardEmployee(Guid.NewGuid(), "TEST", "First", null, "Last", Guid.NewGuid(),
			null, null, null, null, start, null, null);
		var school = Holiday.Create(tenant, year.Id, "Founders Day", Guid.NewGuid(), day, day);
		WorkCalendarHoliday[] overrides = removed
			? [new(Guid.NewGuid(), tenant, year.Id, calendar.Id, day, null, "Founders Day",
				WorkCalendarHolidaySource.CentralCalendar, school.Id, false, null)]
			: [];
		var reader = new HRDashboardCalendarReader(Repository(year), Repository<HrPolicyAssignment>(), Repository(policy),
			Dashboard([], calendar), HolidayResolver(calendar, overrides, school),
			new StaffHolidayReader(null!, null!, null!), Substitute.For<IGroupRepository>(), new AsyncQueryableExecuter([]));

		(await reader.ReadAsync([employee], [day])).Find(employee.Id, day).IsWorkingDay.ShouldBe(working);
	}

	private static WorkCalendarHolidayResolver HolidayResolver(
		WorkCalendarPolicy calendar, WorkCalendarHoliday[]? overrides = null, params Holiday[] school)
	{
		var services = new ServiceCollection()
			.AddSingleton<IAsyncQueryableExecuter>(new AsyncQueryableExecuter([]))
			.AddSingleton(Substitute.For<ICurrentTenant>()).BuildServiceProvider();
		return new(new(() => Repository(calendar)), Repository(overrides ?? []), Repository(school))
			{ LazyServiceProvider = new AbpLazyServiceProvider(services) };
	}

	[Fact]
	public async Task Payroll_policies_are_read_only_for_a_day_off_that_the_persons_payroll_calendar_works_and_a_missing_one_only_once()
	{
		var tenant = Guid.NewGuid();
		var friday = new DateOnly(2026, 10, 16);
		var start = friday.ToDateTime(TimeOnly.MinValue);
		var year = new AcademicYear(Guid.NewGuid(), tenant, "2026", start.AddDays(-30), start.AddDays(30));
		WorkCalendarPolicy NewCalendar(AttendanceWeeklyOffPattern off) => new(Guid.NewGuid(), tenant, year.Id, $"{off}", HrPolicyStatus.Active,
			year.StartDate, year.EndDate, off, [], WorkCalendarHolidaySyncMode.LinkedWithOverrides);
		var weekdays = NewCalendar(AttendanceWeeklyOffPattern.SaturdaySunday);
		var saturdays = NewCalendar(AttendanceWeeklyOffPattern.Sunday);
		var attendance = new AttendancePolicy(Guid.NewGuid(), tenant, year.Id, weekdays.Id, "Attendance",
			HrPolicyStatus.Active, true, AttendanceCaptureMode.ManualStatus, 80, 50, 0,
			AttendanceMissingPunchBehavior.RequiresReview, true, 0, 0, AttendancePenaltyType.None, 0,
			false, 0, false, null, null, AttendanceHolidayWorkBehavior.CompOff, true);
		PayrollPolicy Payroll(Guid calendar, bool isDefault = true) => new(Guid.NewGuid(), tenant, year.Id, calendar, "Payroll", HrPolicyStatus.Active, isDefault,
			DayCalculationType.WorkingDays, null, [], SaturdayWorkPolicy.FullDay, []);
		var staff = Enumerable.Range(0, 65).Select(i => new DashboardEmployee(Guid.NewGuid(), $"T{i}", "Staff", null, $"{i}", Guid.NewGuid(),
			null, null, null, null, start, null, null)).ToList();
		var payroll = new List<PayrollPolicy> { Payroll(weekdays.Id), Payroll(saturdays.Id, isDefault: false) };
		var years = Repository(year);
		var policies = Repository(attendance);
		var payrollPolicies = Repository(payroll);
		var calendars = Repository(weekdays, saturdays);
		var assignments = Repository<HrPolicyAssignment>();
		var groups = Substitute.For<IGroupRepository>();
		var leavePolicies = Substitute.For<ILeavePolicyRepository>();
		leavePolicies.GetActiveDefaultsAsync(default, default, default).ReturnsForAnyArgs(new List<LeavePolicy>());
		using var executer = Services();
		var provider = new AbpLazyServiceProvider(executer);
		var resolver = new HrPolicyResolver(null!, years, payrollPolicies, policies, leavePolicies, calendars,
			new HrPolicyAssignmentResolver(assignments, groups) { LazyServiceProvider = provider }) { LazyServiceProvider = provider };
		using var services = Services(resolver);
		var reader = new HRDashboardCalendarReader(years, assignments, policies, Dashboard(payroll, weekdays, saturdays), HolidayResolver(weekdays),
			new StaffHolidayReader(null!, null!, null!) { LazyServiceProvider = new AbpLazyServiceProvider(services) },
			groups, new AsyncQueryableExecuter([]));
		DateOnly[] days = [friday, friday.AddDays(1), friday.AddDays(2)];

		// The policy that works Saturdays belongs to nobody here.
		(await WorkingDaysAsync()).ShouldBe([true, false, false]);
		await leavePolicies.DidNotReceiveWithAnyArgs().GetActiveDefaultsAsync(default, default, default);

		// The default policy now works Saturdays. Payroll still needs a leave policy, and this school has none for anyone.
		payroll[0] = Payroll(saturdays.Id);
		(await WorkingDaysAsync()).ShouldBe([true, false, false]);
		await leavePolicies.ReceivedWithAnyArgs(1).GetActiveDefaultsAsync(default, default, default);

		async Task<bool?[]> WorkingDaysAsync()
		{
			var calendar = await reader.ReadAsync(staff, [.. days]);
			return days.Select(day => staff.Select(x => calendar.Find(x.Id, day).IsWorkingDay).Distinct().Single()).ToArray();
		}
	}

	private static IHRDashboardQuery Dashboard(List<PayrollPolicy> payroll, params WorkCalendarPolicy[] calendars)
	{
		var dashboard = Substitute.For<IHRDashboardQuery>();
		dashboard.GetPayrollPoliciesAsync().Returns(payroll.AsQueryable());
		dashboard.GetWorkCalendarsAsync().Returns(calendars.AsQueryable());
		return dashboard;
	}

	private static ServiceProvider Services(HrPolicyResolver? resolver = null)
	{
		var services = new ServiceCollection().AddSingleton<IAsyncQueryableExecuter>(new AsyncQueryableExecuter([]));
		if (resolver != null) services.AddSingleton(resolver);
		return services.BuildServiceProvider();
	}

	private static IRepository<T, Guid> Repository<T>(params T[] rows) where T : class, IEntity<Guid> =>
		Repository<T>(rows.ToList());

	private static IRepository<T, Guid> Repository<T>(List<T> rows) where T : class, IEntity<Guid>
	{
		var repo = Substitute.For<IRepository<T, Guid>>();
		repo.GetQueryableAsync().Returns(rows.AsQueryable());
		return repo;
	}
}
