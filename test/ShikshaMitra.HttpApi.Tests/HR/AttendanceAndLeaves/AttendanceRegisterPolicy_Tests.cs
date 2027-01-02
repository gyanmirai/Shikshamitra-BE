using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicSetups;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class AttendanceRegisterPolicy_Tests(ShikshaMitraApiTestFactory factory)
{
	[Fact]
	public async Task Shared_holidays_keep_dated_group_rules_and_direct_priority_without_reloading_the_roster()
	{
		var tenant = Guid.NewGuid();
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(tenant);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var first = new DateTime(2032, 2, 1);
		var day = DateOnly.FromDateTime(first);
		var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync("February", first, first.AddDays(28));
		var calendar = new WorkCalendarPolicy(Guid.NewGuid(), tenant, year.Id, "Weekdays", HrPolicyStatus.Active,
			first, null, AttendanceWeeklyOffPattern.Sunday, [], WorkCalendarHolidaySyncMode.LinkedWithOverrides);
		var payroll = new PayrollPolicy(Guid.NewGuid(), tenant, year.Id, calendar.Id, "Pay", HrPolicyStatus.Active,
			true, DayCalculationType.WorkingDays, null, [], SaturdayWorkPolicy.FullDay, []);
		AttendancePolicy Policy(string name, bool primary) => new(Guid.NewGuid(), tenant, year.Id, calendar.Id, name,
			HrPolicyStatus.Active, primary, AttendanceCaptureMode.ManualStatus, 80, 50, 0,
			AttendanceMissingPunchBehavior.RequiresReview, true, 0, 0, AttendancePenaltyType.None, 0,
			!primary, 0, false, null, null, AttendanceHolidayWorkBehavior.CompOff, true);
		var regular = Policy("Default", true);
		var assigned = Policy("Assigned", false);
		var employee = new EmployeeProjection { EmployeeId = Guid.NewGuid(), Department = "Science" };
		var group = Group.Create(Guid.NewGuid(), tenant, year.Id, "Science", null);
		group.AddEmployeeRule(new GroupEmployeeRule(Guid.NewGuid(), group.Id, GroupSelectionType.RuleBased,
			EmployeeRuleField.Department, RuleOperator.Equals, employee.Department));
		db.AddRange(year, calendar, payroll, regular, assigned, group,
			new WorkCalendarHoliday(Guid.NewGuid(), tenant, year.Id, calendar.Id, day.AddDays(1), null,
				"Festival", WorkCalendarHolidaySource.Manual, null, true, null),
			new LeavePolicy(Guid.NewGuid(), tenant, year.Id, "Leave", first, null, HrPolicyStatus.Active, true),
			new HrPolicyAssignment(Guid.NewGuid(), tenant, year.Id, HrPolicyAssignmentTargetType.Group,
				group.Id.ToString(), null, assigned.Id, payroll.Id, null, first, null, true, priority: 500),
			new HrPolicyAssignment(Guid.NewGuid(), tenant, year.Id, HrPolicyAssignmentTargetType.Employee,
				employee.EmployeeId.ToString(), null, regular.Id, payroll.Id, null, first.AddDays(2), first.AddDays(2), true));
		await db.SaveChangesAsync();
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO "HR_PolicyGroupChanges" ("Id","TenantId","AcademicYearId","GroupId","EmployeeId","EffectiveFrom","WasMember")
			VALUES ({Guid.NewGuid()},{tenant},{year.Id},{group.Id},{employee.EmployeeId},{day.AddDays(1)},{false})
			""");
		var common = await services.GetRequiredService<IAttendanceSummaryCalendarReader>().TryReadSharedAsync(day, day.AddDays(3));
		Assert.NotNull(common);
		var lookup = services.GetRequiredService<AttendanceRegisterLookupReader>();
		using var reads = new SelectCommandCapture(string.Empty, connection: db.Database.GetDbConnection());
		var dates = new[] { day, day.AddDays(1), day.AddDays(2), day.AddDays(3) };
		var (days, _) = await lookup.BuildRosterCalendarAsync([employee], dates, false, false, null, common, expansion: true);
		Assert.NotEmpty(reads.Commands);
		Assert.DoesNotContain(reads.Commands, sql => sql.Contains("AppEmployees", StringComparison.Ordinal) ||
			sql.Contains("AppGroupStudentRules", StringComparison.Ordinal));
		Assert.Equal(regular.Id, days[(employee.EmployeeId, day)].Policy?.Id);
		Assert.True(days[(employee.EmployeeId, day)].IsWeeklyOff);
		Assert.Equal(assigned.Id, days[(employee.EmployeeId, day.AddDays(1))].Policy?.Id);
		Assert.Equal("Festival", days[(employee.EmployeeId, day.AddDays(1))].Holiday?.Name);
		Assert.Equal(regular.Id, days[(employee.EmployeeId, day.AddDays(2))].Policy?.Id);
		Assert.Equal(assigned.Id, days[(employee.EmployeeId, day.AddDays(3))].Policy?.Id);

		employee.Department = "Arts";
		group.AddMember(new GroupMember(Guid.NewGuid(), group.Id, GroupMemberType.Employee, employee.EmployeeId));
		await db.SaveChangesAsync();
		var (manual, _) = await lookup.BuildRosterCalendarAsync([employee], dates, false, false, null, common, expansion: true);
		Assert.True(assigned.Id == manual[(employee.EmployeeId, day.AddDays(3))].Policy?.Id, "Manual group member");

		group.SetAudienceExclusions(null, [employee.EmployeeId]);
		await db.SaveChangesAsync();
		var (reopened, _) = await lookup.BuildRosterCalendarAsync([employee], dates, false, false, null, common, expansion: true);
		Assert.All(reopened.Values, row => Assert.Equal(regular.Id, row.Policy?.Id));

		// The exclusion became effective after the requested period. A different school's change cannot override it.
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO "HR_PolicyGroupChanges" ("Id","TenantId","AcademicYearId","GroupId","EmployeeId","EffectiveFrom","WasMember")
			VALUES ({Guid.NewGuid()},{tenant},{year.Id},{group.Id},{employee.EmployeeId},{day.AddDays(7)},{true}),
			       ({Guid.NewGuid()},{Guid.NewGuid()},{year.Id},{group.Id},{employee.EmployeeId},{day.AddDays(6)},{false})
			""");
		var (historical, _) = await lookup.BuildRosterCalendarAsync([employee], dates, false, false, null, common, expansion: true);
		Assert.True(assigned.Id == historical[(employee.EmployeeId, day.AddDays(3))].Policy?.Id, "Historical group member");
	}

	[Fact]
	public async Task Expansion_requires_the_same_policy_identity_and_rechecks_assignments_through_month_end()
	{
		var tenant = Guid.NewGuid();
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(tenant);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var reader = services.GetRequiredService<IAttendanceRegisterPolicyReader>();
		var first = new DateTime(2032, 2, 1);
		var last = first.AddDays(28);
		var sunday = new DateOnly(2032, 2, 8);
		var monday = sunday.AddDays(1);
		var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync("February", first, last);
		var calendar = new WorkCalendarPolicy(Guid.NewGuid(), tenant, year.Id, "Weekdays", HrPolicyStatus.Active,
			first, null, AttendanceWeeklyOffPattern.Sunday, [], WorkCalendarHolidaySyncMode.LinkedWithOverrides);
		AttendancePolicy Policy(string name, bool primary) => new(Guid.NewGuid(), tenant, year.Id, calendar.Id, name,
			HrPolicyStatus.Active, primary, AttendanceCaptureMode.ManualStatus, 80, 50, 0,
			AttendanceMissingPunchBehavior.RequiresReview, true, 0, 0, AttendancePenaltyType.None, 0,
			false, 0, false, null, null, AttendanceHolidayWorkBehavior.CompOff, true);
		var regular = Policy("Regular", true);
		var other = Policy("Other", false);
		var payroll = Guid.NewGuid();
		HrPolicyAssignment Assignment(Guid schoolId, Guid policy) =>
			new(Guid.NewGuid(), schoolId, year.Id, HrPolicyAssignmentTargetType.Group, Guid.NewGuid().ToString(),
				null, policy, payroll, null, last, last, true);
		var assignment = Assignment(tenant, regular.Id);
		db.AddRange(year, calendar, regular, other, assignment, Assignment(Guid.NewGuid(), other.Id));
		await db.SaveChangesAsync();

		var employee = new EmployeeProjection { EmployeeId = Guid.NewGuid() };
		var proof = new AttendanceSummaryCalendar(regular.CaptureMode, new Dictionary<DateOnly, string> { [monday] = "Festival" });
		var (days, _) = await services.GetRequiredService<AttendanceRegisterLookupReader>()
			.BuildRosterCalendarAsync([employee], [sunday, monday], false, false, null, proof);
		Assert.True(days[(employee.EmployeeId, sunday)].IsWeeklyOff);
		Assert.False(days[(employee.EmployeeId, monday)].IsWeeklyOff);
		Assert.Equal("Festival", days[(employee.EmployeeId, monday)].Holiday?.Name);
		Assert.Equal(regular.Id, days[(employee.EmployeeId, monday)].Policy?.Id);

		// The same mode and calendar can still have a different early exit or grace rule.
		assignment.Update(other.Id, payroll, null, last, last, true);
		await db.SaveChangesAsync();
		Assert.Null(await reader.TryReadAsync(employee.EmployeeId, sunday, monday, sharedHolidays: false));
		// A direct assignment for someone else cannot win. Moving it to the selected
		// employee on leap day must invalidate the proof even for a mid-month read.
		var colleague = Guid.NewGuid();
		assignment.UpdateTarget(HrPolicyAssignmentTargetType.Employee, colleague.ToString("D"));
		await db.SaveChangesAsync();
		Assert.NotNull(await reader.TryReadAsync(employee.EmployeeId, sunday, monday, sharedHolidays: false));
		Assert.Null(await reader.TryReadAsync(colleague, sunday, monday, sharedHolidays: false));
		assignment.UpdateTarget(HrPolicyAssignmentTargetType.Employee, employee.EmployeeId.ToString("D"));
		await db.SaveChangesAsync();
		Assert.Null(await reader.TryReadAsync(employee.EmployeeId, sunday, monday, sharedHolidays: false));
		db.Remove(assignment);
		await db.SaveChangesAsync();
		Assert.NotNull(await reader.TryReadAsync(employee.EmployeeId, sunday, monday, sharedHolidays: false));
		calendar.Archive();
		await db.SaveChangesAsync();
		Assert.Null(await reader.TryReadAsync(employee.EmployeeId, sunday, monday, sharedHolidays: false));
	}
}
