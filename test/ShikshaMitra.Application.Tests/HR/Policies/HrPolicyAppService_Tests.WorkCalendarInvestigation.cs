using System;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyAppService_Tests
{
	[Fact]
	public async Task WorkCalendarInvestigation_ResolvesOutsideCalendarDates()
	{
		var context = await CreatePolicyContextAsync();
		var calendar = await _workCalendarPolicyRepository.GetAsync(context.WorkCalendar.Id);
		calendar.Update(calendar.Name, calendar.Status, new DateTime(2026, 9, 1),
			new DateTime(2026, 9, 30), calendar.WeeklyOffPattern,
			calendar.GetCustomWeeklyOffs(), calendar.HolidaySyncMode);
		await _workCalendarPolicyRepository.UpdateAsync(calendar, autoSave: true);
		var employee = await CreateActiveLeaveImpactEmployeeAsync();
		await WithUnitOfWorkAsync(async () =>
		{
			var attendance = GetRequiredService<HrAttendanceWorkCalendarResolver>();
			var policies = GetRequiredService<HrPolicyResolver>();
			foreach (var date in new[] { new DateTime(2026, 8, 10), new DateTime(2026, 9, 10), new DateTime(2026, 10, 12) })
			{
				var resolvedCalendar = await attendance.ResolveAsync(employee.Id, date, context.AcademicYearId);
				resolvedCalendar.Id.ShouldBe(calendar.Id);
				var resolved = await policies.ResolveAsync(employee.Id, date, context.AcademicYearId);
				resolved.PayrollWorkCalendarPolicy.Id.ShouldBe(calendar.Id);
			}
		});
	}

	[Fact]
	public async Task WorkCalendarInvestigation_LinkedHolidayAppearsInManagementCounts()
	{
		var year = await CreateAcademicYearAsync();
		var calendar = await CreateWorkCalendarAsync(year, "Linked count");
		var date = new DateTime(2026, 8, 10);
		await CreateHolidayAsync(year, "Central closure", date);
		await WithUnitOfWorkAsync(async () =>
		{
			var resolver = GetRequiredService<WorkCalendarHolidayResolver>();
			var included = await resolver.GetIncludedAsync(calendar.Id, date.Year, date.Month);
			included.Count.ShouldBe(1);
		});
		var detail = await _workCalendars.GetAsync(calendar.Id);
		var list = await _workCalendars.GetListAsync(new PolicyListRequestDto
		{
			AcademicYearId = year,
			Search = calendar.Name
		});
		detail.HolidaySummary.IncludedCount.ShouldBe(1);
		list.Items.Single().HolidaySummary.IncludedCount.ShouldBe(1);
		// The holiday route returns only the rows saved on this calendar.
		(await _workCalendars.GetHolidaysAsync(calendar.Id)).Count.ShouldBe(0);
	}

	[Fact]
	public async Task WorkCalendarInvestigation_SnapshotEditStopsDynamicHolidays()
	{
		var year = await CreateAcademicYearAsync();
		var input = BuildWorkCalendarInput(year, []);
		var calendar = await _workCalendars.CreateAsync(input);
		var date = new DateTime(2026, 8, 10);
		await CreateHolidayAsync(year, "Central closure", date);
		await WithUnitOfWorkAsync(async () =>
		{
			var resolver = GetRequiredService<WorkCalendarHolidayResolver>();
			(await resolver.GetIncludedAsync(calendar.Id, date.Year, date.Month)).Count.ShouldBe(1);
		});
		input.Name += " renamed";
		input.HolidaySyncMode = "snapshot";
		var updated = await _workCalendars.UpdateAsync(calendar.Id, input);
		updated.HolidaySyncMode.ShouldBe("snapshot");
		await WithUnitOfWorkAsync(async () =>
		{
			var resolver = GetRequiredService<WorkCalendarHolidayResolver>();
			(await resolver.GetIncludedAsync(calendar.Id, date.Year, date.Month)).Count.ShouldBe(0);
		});
	}
}
