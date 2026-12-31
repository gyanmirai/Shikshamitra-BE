using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Payroll.Settings;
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
public class AttendanceSummaryCalendar_Tests(ShikshaMitraApiTestFactory factory)
{
	[Fact]
	public async Task Matching_holidays_can_be_shared_independently_of_capture_mode_and_assignment_dates()
	{
		var tenant = Guid.NewGuid();
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(tenant);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var reader = services.GetRequiredService<IAttendanceSummaryCalendarReader>();
		var first = new DateTime(2032, 1, 1);
		var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync("Spring", first, first.AddMonths(4));
		var day = new DateOnly(2032, 2, 10);
		WorkCalendarPolicy Calendar(string name) => new(Guid.NewGuid(), tenant, year.Id, name, HrPolicyStatus.Active,
			first, null, AttendanceWeeklyOffPattern.Sunday, [], WorkCalendarHolidaySyncMode.LinkedWithOverrides);
		AttendancePolicy Attendance(WorkCalendarPolicy calendar, bool primary, AttendanceCaptureMode mode) =>
			new(Guid.NewGuid(), tenant, year.Id, calendar.Id, $"{calendar.Name} {mode}", HrPolicyStatus.Active, primary, mode,
				80, 50, 0, AttendanceMissingPunchBehavior.RequiresReview, true, 0, 0, AttendancePenaltyType.None, 0,
				false, 0, false, null, null, AttendanceHolidayWorkBehavior.CompOff, true);
		PayrollPolicy Payroll(WorkCalendarPolicy calendar, bool primary) => new(Guid.NewGuid(), tenant, year.Id, calendar.Id,
			calendar.Name, HrPolicyStatus.Active, primary, DayCalculationType.WorkingDays, null, [], SaturdayWorkPolicy.FullDay,
			primary ? [] : [new PayrollHolidayOverride(first, "Other month", false)]);
		var regular = Calendar("Regular");
		var assigned = Calendar("Assigned");
		var attendance = Attendance(assigned, false, AttendanceCaptureMode.ManualStatus);
		var payroll = Payroll(assigned, false);
		var regularPayroll = Payroll(regular, true);
		var holiday = Holiday.Create(tenant, year.Id, "Festival", Guid.NewGuid(), day, day);
		var assignment = new HrPolicyAssignment(Guid.NewGuid(), tenant, year.Id, HrPolicyAssignmentTargetType.Group,
			Guid.NewGuid().ToString(), null, attendance.Id, payroll.Id, null, first, null, true);
		db.AddRange(year, regular, assigned, attendance, payroll, holiday, assignment,
			Attendance(regular, true, AttendanceCaptureMode.ManualStatus), regularPayroll,
			new LeavePolicy(Guid.NewGuid(), tenant, year.Id, "Leave", first, null, HrPolicyStatus.Active, true));

		async Task<AttendanceSummaryCalendar?> ReadAsync()
		{
			await db.SaveChangesAsync();
			return await reader.TryReadSharedAsync(day, day.AddDays(1));
		}

		async Task CheckSharedAsync()
		{
			var result = Assert.IsType<AttendanceSummaryCalendar>(await ReadAsync());
			Assert.Equal(AttendanceCaptureMode.ManualStatus, result.Mode);
			Assert.Equal("Festival", Assert.Single(result.Holidays).Value);
		}

		await CheckSharedAsync();
		// Explicit leave is common on both group and staff assignments. The register
		// needs a usable policy in this school and year, but none of its leave rules.
		var assignedLeave = new LeavePolicy(Guid.NewGuid(), tenant, year.Id, "Assigned leave", first, null, HrPolicyStatus.Active);
		db.Add(assignedLeave);
		assignment.Update(attendance.Id, payroll.Id, assignedLeave.Id, first, null, true);
		await CheckSharedAsync();
		assignedLeave.Deactivate();
		Assert.Null(await ReadAsync());
		assignedLeave.Activate();
		await CheckSharedAsync();
		var moved = new WorkCalendarHoliday(Guid.NewGuid(), tenant, year.Id, assigned.Id, day.AddDays(5), null,
			"Moved outside", WorkCalendarHolidaySource.CentralCalendar, holiday.Id, true, null);
		db.Add(moved);
		Assert.Null(await ReadAsync());
		db.Remove(moved);
		await CheckSharedAsync();
		payroll.Update(assigned.Id, "Assigned", HrPolicyStatus.Active, false, DayCalculationType.WorkingDays,
			null, [], SaturdayWorkPolicy.FullDay, [new PayrollHolidayOverride(day.ToDateTime(TimeOnly.MinValue), "Override", true)]);
		Assert.Null(await ReadAsync());
		payroll.Update(assigned.Id, "Assigned", HrPolicyStatus.Active, false, DayCalculationType.WorkingDays,
			null, [], SaturdayWorkPolicy.FullDay, []);
		await CheckSharedAsync();
		var alternative = Attendance(assigned, false, AttendanceCaptureMode.ManualWithTime);
		db.Add(alternative);
		assignment.Update(alternative.Id, payroll.Id, null, first, null, true);
		var mixed = Assert.IsType<AttendanceSummaryCalendar>(await ReadAsync());
		Assert.Null(mixed.Mode);
		Assert.Equal("Festival", Assert.Single(mixed.Holidays).Value);

		// A different payroll calendar and a mid-month change still agree on both requested days.
		assignment.Update(alternative.Id, regularPayroll.Id, null, day.AddDays(1).ToDateTime(TimeOnly.MinValue), null, true);
		var partial = Assert.IsType<AttendanceSummaryCalendar>(await ReadAsync());
		Assert.Null(partial.Mode);
		Assert.Equal(mixed.Holidays, partial.Holidays);
		var different = new WorkCalendarHoliday(Guid.NewGuid(), tenant, year.Id, assigned.Id, day, null,
			"Different name", WorkCalendarHolidaySource.CentralCalendar, holiday.Id, true, null);
		db.Add(different);
		Assert.Null(await ReadAsync());
		db.Remove(different);
		var inactive = Calendar("Inactive payroll");
		var inactivePayroll = Payroll(inactive, false);
		inactive.Archive();
		db.AddRange(inactive, inactivePayroll);
		assignment.Update(attendance.Id, inactivePayroll.Id, null, first, null, true);
		Assert.Null(await ReadAsync());
		assignment.Update(attendance.Id, regularPayroll.Id, Guid.NewGuid(), first, null, true);
		Assert.Null(await ReadAsync());
		assignment.Update(attendance.Id, Guid.NewGuid(), null, first, null, true);
		Assert.Null(await ReadAsync());
		assignment.Update(Guid.NewGuid(), payroll.Id, null, first, null, true);
		Assert.Null(await ReadAsync());
	}

	[Theory]
	[InlineData(WorkCalendarHolidaySyncMode.LinkedWithOverrides)]
	[InlineData(WorkCalendarHolidaySyncMode.Snapshot)]
	public async Task Only_unambiguous_defaults_can_share_a_summary_through_payroll_month_end(WorkCalendarHolidaySyncMode sync)
	{
		var tenant = Guid.NewGuid();
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(tenant);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var reader = services.GetRequiredService<IAttendanceSummaryCalendarReader>();
		var years = services.GetRequiredService<AcademicYearManager>();
		var first = new DateTime(2032, 2, 1);
		var last = first.AddDays(28);
		var day = DateOnly.FromDateTime(first.AddDays(9));
		var year = await years.CreateAsync("Feb", first, last);
		var calendar = new WorkCalendarPolicy(Guid.NewGuid(), tenant, year.Id, "Staff", HrPolicyStatus.Active,
			first, null, AttendanceWeeklyOffPattern.Sunday, [], sync);
		AttendancePolicy Attendance(string name, Guid calendarId) => new(Guid.NewGuid(), tenant, year.Id, calendarId, name,
			HrPolicyStatus.Active, true, AttendanceCaptureMode.ManualStatus, 80, 50, 0,
			AttendanceMissingPunchBehavior.RequiresReview, true, 0, 0, AttendancePenaltyType.None, 0,
			false, 0, false, null, null, AttendanceHolidayWorkBehavior.CompOff, true);
		var attendance = Attendance("Attendance", calendar.Id);
		var payroll = new PayrollPolicy(Guid.NewGuid(), tenant, year.Id, calendar.Id, "Payroll", HrPolicyStatus.Active,
			true, DayCalculationType.WorkingDays, null, [], SaturdayWorkPolicy.FullDay, []);
		var leave = new LeavePolicy(Guid.NewGuid(), tenant, year.Id, "Leave", first, null, HrPolicyStatus.Active, true);
		var moved = Holiday.Create(tenant, year.Id, "Moved", Guid.NewGuid(), day, day);
		var excluded = Holiday.Create(tenant, year.Id, "Excluded", Guid.NewGuid(), day.AddDays(1), day.AddDays(1));
		db.AddRange(year, calendar, attendance, payroll, leave, moved, excluded,
			Holiday.Create(tenant, year.Id, "School", Guid.NewGuid(), day.AddDays(2), day.AddDays(4)),
			new WorkCalendarHoliday(Guid.NewGuid(), tenant, year.Id, calendar.Id, day.AddDays(-1), null,
				"Moved", WorkCalendarHolidaySource.CentralCalendar, moved.Id, true, null),
			new WorkCalendarHoliday(Guid.NewGuid(), tenant, year.Id, calendar.Id, day.AddDays(1), null,
				"Excluded", WorkCalendarHolidaySource.CentralCalendar, excluded.Id, false, null),
			new WorkCalendarHoliday(Guid.NewGuid(), tenant, year.Id, calendar.Id, day.AddDays(3), null,
				"Staff", WorkCalendarHolidaySource.Manual, null, true, null),
			new WorkCalendarHoliday(Guid.NewGuid(), Guid.NewGuid(), year.Id, calendar.Id, day, null,
				"Other school", WorkCalendarHolidaySource.Manual, null, true, null));

		async Task<AttendanceSummaryCalendar?> ReadAsync()
		{
			await db.SaveChangesAsync();
			return await reader.TryReadSharedAsync(day, day.AddDays(3));
		}

		var shared = Assert.IsType<AttendanceSummaryCalendar>(await ReadAsync());
		Assert.Equal(AttendanceCaptureMode.ManualStatus, shared.Mode);
		Assert.DoesNotContain(day, shared.Holidays.Keys);
		Assert.DoesNotContain(day.AddDays(1), shared.Holidays.Keys);
		Assert.DoesNotContain(day.AddDays(4), shared.Holidays.Keys);
		if (sync == WorkCalendarHolidaySyncMode.LinkedWithOverrides)
		{
			Assert.Equal("School", shared.Holidays[day.AddDays(2)]);
			Assert.Equal("School", shared.Holidays[day.AddDays(3)]);
		}
		else Assert.Equal("Staff", Assert.Single(shared.Holidays).Value);

		var assignment = new HrPolicyAssignment(Guid.NewGuid(), tenant, year.Id, HrPolicyAssignmentTargetType.Employee,
			Guid.NewGuid().ToString(), null, attendance.Id, payroll.Id, null, last, last, true);
		db.Add(assignment);
		var partial = Assert.IsType<AttendanceSummaryCalendar>(await ReadAsync());
		Assert.Equal(shared.Mode, partial.Mode);
		Assert.Equal(shared.Holidays, partial.Holidays);
		var monthEndLeave = new LeavePolicy(Guid.NewGuid(), tenant, year.Id, "Month end", first, null, HrPolicyStatus.Active);
		var otherSchool = new LeavePolicy(Guid.NewGuid(), Guid.NewGuid(), year.Id, "Other school", first, null, HrPolicyStatus.Active);
		var nextYear = await years.CreateAsync("March", last.AddDays(1), last.AddMonths(1));
		var otherYear = new LeavePolicy(Guid.NewGuid(), tenant, nextYear.Id, "Other year", last.AddDays(1), null, HrPolicyStatus.Active);
		db.AddRange(monthEndLeave, otherSchool, nextYear, otherYear);
		foreach (var invalid in new[] { otherSchool.Id, otherYear.Id })
		{
			assignment.Update(attendance.Id, payroll.Id, invalid, last, last, true);
			Assert.Null(await ReadAsync());
		}
		assignment.Update(attendance.Id, payroll.Id, monthEndLeave.Id, last, last, true);
		Assert.NotNull(await ReadAsync());
		db.Remove(monthEndLeave);
		Assert.Null(await ReadAsync());
		db.Remove(assignment);
		Assert.NotNull(await ReadAsync());

		var broken = Attendance("Broken reference", Guid.NewGuid());
		db.Add(broken);
		Assert.Null(await ReadAsync());
		db.Remove(broken);
		Assert.NotNull(await ReadAsync());

		payroll.Update(calendar.Id, "Payroll", HrPolicyStatus.Active, true, DayCalculationType.WorkingDays,
			null, [], SaturdayWorkPolicy.FullDay, [new PayrollHolidayOverride(first, "Payroll only", true)]);
		Assert.Null(await ReadAsync());
		payroll.Update(calendar.Id, "Payroll", HrPolicyStatus.Active, true, DayCalculationType.WorkingDays,
			null, [], SaturdayWorkPolicy.FullDay, []);
		Assert.NotNull(await ReadAsync());
		db.Add(await years.CreateAsync("Overlap", last, last.AddDays(1)));
		Assert.Null(await ReadAsync());
	}
}
