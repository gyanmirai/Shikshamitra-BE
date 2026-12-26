using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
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
		var assignments = new List<HrPolicyAssignment> { Assignment(Guid.NewGuid(), start.AddDays(1)) };
		var reader = new HRDashboardCalendarReader(Repository(year), Repository(assignments), Repository(policy),
			Repository(calendar), Repository<WorkCalendarHoliday>(), groups, new AsyncQueryableExecuter([]));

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

	private static IRepository<T, Guid> Repository<T>(params T[] rows) where T : class, IEntity<Guid> =>
		Repository<T>(rows.ToList());

	private static IRepository<T, Guid> Repository<T>(List<T> rows) where T : class, IEntity<Guid>
	{
		var repo = Substitute.For<IRepository<T, Guid>>();
		repo.GetQueryableAsync().Returns(rows.AsQueryable());
		return repo;
	}
}
