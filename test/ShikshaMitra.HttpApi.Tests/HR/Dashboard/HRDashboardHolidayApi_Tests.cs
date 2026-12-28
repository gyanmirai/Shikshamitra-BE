using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Calendar.HolidayTypes;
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

/// <summary>Publishes a school holiday, so it needs a school of its own.</summary>
[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class HRDashboardHolidayApi_Tests : ShikshaMitraApiTestBase, IClassFixture<IsolatedHrCalendarTestFactory>
{
	private const string BaseUrl = "/api/hr/dashboard";
	private const string SchoolHoliday = "School holiday";

	private static readonly DateOnly Wednesday = SeededAttendanceCalendar.WorkingDay;
	private static readonly DateOnly Thursday = Wednesday.AddDays(1);
	private static readonly DateOnly Friday = Wednesday.AddDays(2);
	private static readonly DateOnly Saturday = Wednesday.AddDays(3);
	private static readonly DateOnly Sunday = Wednesday.AddDays(4);
	private static readonly DateOnly[] Week = [Wednesday, Thursday, Friday, Saturday, Sunday];

	// Every calendar has Sunday off. Only the closed one has its own holiday, on Wednesday.
	private enum Calendar { Open, Closed, SaturdayOff, Linked, LinkedWithHolidayExcluded }

	/// <param name="Open">The days that need a mark from this person.</param>
	/// <param name="Holidays">The days that the register names as a holiday. A plain weekly off is closed without a name.</param>
	private sealed record Case(string Name, Calendar Attendance, Calendar Payroll, DateOnly[] Open, DateOnly[] Holidays,
		SaturdayWorkPolicy Saturdays = SaturdayWorkPolicy.FullDay, DateOnly? PayrollHoliday = null,
		HrPolicyStatus PayrollStatus = HrPolicyStatus.Active, Calendar? PayrollFromLaterInTheMonth = null);

	private static readonly Case[] Cases =
	[
		new("Both open", Calendar.Open, Calendar.Open, [Wednesday, Thursday, Friday, Saturday], []),
		new("Both closed", Calendar.Closed, Calendar.Closed, [Thursday, Friday, Saturday], [Wednesday]),
		new("Payroll open", Calendar.Closed, Calendar.Open, [Wednesday, Thursday, Friday, Saturday], []),
		new("Attendance open", Calendar.Open, Calendar.Closed, [Wednesday, Thursday, Friday, Saturday], []),
		new("Payroll holiday", Calendar.Closed, Calendar.Open, [Thursday, Friday, Saturday], [Wednesday], PayrollHoliday: Wednesday),
		new("Payroll unusable", Calendar.Closed, Calendar.Open, [Thursday, Friday, Saturday], [Wednesday], PayrollStatus: HrPolicyStatus.Draft),
		new("Payroll opens later", Calendar.Closed, Calendar.Closed, [Wednesday, Thursday, Friday, Saturday], [],
			PayrollFromLaterInTheMonth: Calendar.Open),
		new("Saturday full", Calendar.SaturdayOff, Calendar.Open, [Wednesday, Thursday, Friday, Saturday], []),
		new("Saturday half", Calendar.SaturdayOff, Calendar.Open, [Wednesday, Thursday, Friday, Saturday], [], SaturdayWorkPolicy.HalfDay),
		new("Saturday unpaid", Calendar.SaturdayOff, Calendar.Open, [Wednesday, Thursday, Friday], [], SaturdayWorkPolicy.Off),
		new("Saturday payroll holiday", Calendar.SaturdayOff, Calendar.Open, [Wednesday, Thursday, Friday], [], PayrollHoliday: Saturday),
		new("School holiday", Calendar.Linked, Calendar.Linked, [Wednesday, Friday, Saturday], [Thursday]),
		new("School holiday, payroll open", Calendar.Linked, Calendar.Open, [Wednesday, Thursday, Friday, Saturday], []),
		new("School holiday excluded", Calendar.LinkedWithHolidayExcluded, Calendar.LinkedWithHolidayExcluded,
			[Wednesday, Thursday, Friday, Saturday], [])
	];

	public HRDashboardHolidayApi_Tests(IsolatedHrCalendarTestFactory factory) : base(factory) { }

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Dashboards_Should_Expect_A_Mark_On_The_Same_Days_As_The_Register()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var marker = $"Holiday{Guid.NewGuid():N}";
		var staff = new Dictionary<Guid, Case>();
		foreach (var (item, index) in Cases.Select((item, index) => (item, index)))
		{
			var created = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"{marker}{(char)('A' + index)}",
				dateOfJoining: Wednesday.AddDays(-15).ToDateTime(TimeOnly.MinValue), department: marker);
			await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, created.Id);
			staff.Add(created.Id, item);
		}
		await AssignCalendarsAsync(staff);

		var register = (await Client.GetFromJsonAsync<AttendanceRegisterResponse>(
			$"/api/hr/attendance/register?search={marker}&startDate={Week[0]:yyyy-MM-dd}&endDate={Week[^1]:yyyy-MM-dd}&maxResultCount=100", JsonOptions))!;
		var week = (await ReadAttendanceAsync(Sunday)).Trend.ToDictionary(day => day.Date);
		var differences = new List<string>();
		foreach (var date in Week)
		{
			var people = (await Client.GetFromJsonAsync<HRDashboardStaffPageDto>(
				$"{BaseUrl}/staff?date={date:yyyy-MM-dd}&search={marker}&maxResultCount=100", JsonOptions))!.Items.ToDictionary(x => x.EmployeeId);
			people.Count.ShouldBe(Cases.Length);
			foreach (var (id, item) in staff)
			{
				var row = register.Items.Single(x => x.EmployeeId == id && x.AttendanceDate == $"{date:yyyy-MM-dd}");
				row.IsHoliday.ShouldBe(item.Holidays.Contains(date), $"Register, {item.Name}, {date.DayOfWeek}");
				var expected = item.Open.Contains(date) ? HRDashboardDailyStatus.NotMarked : HRDashboardDailyStatus.NotScheduled;
				if (people[id].Status != expected) differences.Add($"{item.Name}, {date.DayOfWeek}: {people[id].Status} instead of {expected}");
			}

			// The week, the selected day and the HR overview read different date ranges and must still agree.
			var attendance = await ReadAttendanceAsync(date);
			var overview = (await Client.GetFromJsonAsync<HRDashboardOverviewDto>($"{BaseUrl}/overview?date={date:yyyy-MM-dd}", JsonOptions))!;
			Counts(overview.Summary!).ShouldBe(Counts(attendance.Summary), $"Overview, {date.DayOfWeek}");
			Counts(week[$"{date:yyyy-MM-dd}"]).ShouldBe(Counts(attendance.Summary), $"Week, {date.DayOfWeek}");
			var group = attendance.Groups!.Single(x => x.Name == marker);
			(group.StaffCount, group.NotMarked, group.NotScheduled).ShouldBe((Cases.Length,
				people.Values.Count(x => x.Status == HRDashboardDailyStatus.NotMarked),
				people.Values.Count(x => x.Status == HRDashboardDailyStatus.NotScheduled)), $"Department, {date.DayOfWeek}");
		}
		differences.ShouldBeEmpty();
	}

	private async Task<HRAttendanceDashboardDto> ReadAttendanceAsync(DateOnly date) =>
		(await Client.GetFromJsonAsync<HRAttendanceDashboardDto>($"{BaseUrl}/attendance?date={date:yyyy-MM-dd}", JsonOptions))!;

	private static (int, int, int, int) Counts(HRDashboardDailyCountsDto day) =>
		(day.StaffCount, day.NotMarked, day.NotScheduled, day.NeedsSetup);

	private async Task AssignCalendarsAsync(Dictionary<Guid, Case> staff)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var day = Wednesday.ToDateTime(TimeOnly.MinValue);
		var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(x => x.StartDate <= day && x.EndDate >= day);
		var type = (await services.GetRequiredService<IRepository<HolidayType, Guid>>().GetListAsync()).First();
		var schoolHoliday = await services.GetRequiredService<IRepository<Holiday, Guid>>().InsertAsync(
			Holiday.Create(tenantId, year.Id, SchoolHoliday, type.Id, Thursday, Thursday));

		var calendars = new Dictionary<Calendar, Guid>();
		foreach (var kind in Enum.GetValues<Calendar>())
		{
			var calendar = await services.GetRequiredService<IRepository<WorkCalendarPolicy, Guid>>().InsertAsync(new(
				Guid.NewGuid(), tenantId, year.Id, $"{kind} calendar", HrPolicyStatus.Active, year.StartDate, year.EndDate,
				kind == Calendar.SaturdayOff ? AttendanceWeeklyOffPattern.SaturdaySunday : AttendanceWeeklyOffPattern.Sunday, null,
				kind is Calendar.Linked or Calendar.LinkedWithHolidayExcluded
					? WorkCalendarHolidaySyncMode.LinkedWithOverrides : WorkCalendarHolidaySyncMode.Snapshot));
			calendars.Add(kind, calendar.Id);
		}
		await AddHolidayAsync(Calendar.Closed, Wednesday, "Local festival", null, included: true);
		await AddHolidayAsync(Calendar.LinkedWithHolidayExcluded, Thursday, SchoolHoliday, schoolHoliday.Id, included: false);

		foreach (var (employeeId, item) in staff)
		{
			var attendance = await services.GetRequiredService<IRepository<AttendancePolicy, Guid>>().InsertAsync(new(
				Guid.NewGuid(), tenantId, year.Id, calendars[item.Attendance], $"{item.Name} attendance", HrPolicyStatus.Active, false,
				AttendanceCaptureMode.ManualStatus, 75, 50, 0, AttendanceMissingPunchBehavior.RequiresReview, true, 0, 0,
				AttendancePenaltyType.None, 0, false, 0, false, null, null, AttendanceHolidayWorkBehavior.CompOff, true));
			var later = Wednesday.AddDays(13).ToDateTime(TimeOnly.MinValue);
			var changes = item.PayrollFromLaterInTheMonth is not null;
			await AssignAsync(item.Payroll, year.StartDate, changes ? later.AddDays(-1) : null);
			if (item.PayrollFromLaterInTheMonth is { } next) await AssignAsync(next, later, null);

			async Task AssignAsync(Calendar payrollCalendar, DateTime from, DateTime? to)
			{
				var payroll = await services.GetRequiredService<IRepository<PayrollPolicy, Guid>>().InsertAsync(new(
					Guid.NewGuid(), tenantId, year.Id, calendars[payrollCalendar], $"{item.Name} payroll from {from:yyyy-MM-dd}",
					item.PayrollStatus, false, DayCalculationType.WorkingDays, null, null, item.Saturdays,
					item.PayrollHoliday is { } date ? [new(date.ToDateTime(TimeOnly.MinValue), "Payroll holiday", true)] : []));
				await services.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>().InsertAsync(new(
					Guid.NewGuid(), tenantId, year.Id, HrPolicyAssignmentTargetType.Employee, employeeId.ToString("D"), item.Name,
					attendance.Id, payroll.Id, null, from, to, true, priority: 100));
			}
		}
		await unit.CompleteAsync();

		Task AddHolidayAsync(Calendar kind, DateOnly date, string name, Guid? schoolHolidayId, bool included) =>
			services.GetRequiredService<IRepository<WorkCalendarHoliday, Guid>>().InsertAsync(new(
				Guid.NewGuid(), tenantId, year.Id, calendars[kind], date, null, name,
				schoolHolidayId is null ? WorkCalendarHolidaySource.Manual : WorkCalendarHolidaySource.CentralCalendar,
				schoolHolidayId, included, null));
	}
}
