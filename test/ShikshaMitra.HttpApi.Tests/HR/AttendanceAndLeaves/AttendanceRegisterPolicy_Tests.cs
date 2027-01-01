using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Policies;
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
		Assert.Null(await reader.TryReadUniformAsync(employee.EmployeeId, sunday, monday));
		// A direct assignment for someone else cannot win. Moving it to the selected
		// employee on leap day must invalidate the proof even for a mid-month read.
		var colleague = Guid.NewGuid();
		assignment.UpdateTarget(HrPolicyAssignmentTargetType.Employee, colleague.ToString("D"));
		await db.SaveChangesAsync();
		Assert.NotNull(await reader.TryReadUniformAsync(employee.EmployeeId, sunday, monday));
		Assert.Null(await reader.TryReadUniformAsync(colleague, sunday, monday));
		assignment.UpdateTarget(HrPolicyAssignmentTargetType.Employee, employee.EmployeeId.ToString("D"));
		await db.SaveChangesAsync();
		Assert.Null(await reader.TryReadUniformAsync(employee.EmployeeId, sunday, monday));
		db.Remove(assignment);
		await db.SaveChangesAsync();
		Assert.NotNull(await reader.TryReadUniformAsync(employee.EmployeeId, sunday, monday));
		calendar.Archive();
		await db.SaveChangesAsync();
		Assert.Null(await reader.TryReadUniformAsync(employee.EmployeeId, sunday, monday));
	}
}