using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Calendar.HolidayTypes;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll;

public partial class RunPayrollApi_Tests
{
	private const string TakeAttendanceUrl = "/api/hr/attendance/take-attendance/day";

	[PayrollWorkflowPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task A_shared_holiday_closes_attendance_only_for_the_group_that_has_the_day_off()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		const string month = "2026-07";
		var holiday = new DateOnly(2026, 7, 8);
		var joining = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
		var working = await CreateHolidayStaffAsync("HolidayWorking", joining, holiday, dayOff: false);
		var away = await CreateHolidayStaffAsync("HolidayAway", joining, holiday, dayOff: true);
		await PublishSchoolHolidayAsync(holiday);

		var day = await ReadHolidayDayAsync(holiday, "Holiday");
		day.Items.Single(x => x.EmployeeId == working).IsHoliday.ShouldBeFalse();
		day.Items.Single(x => x.EmployeeId == away).HolidayName.ShouldBe("Local festival");
		day.Summary.OnHoliday.ShouldBe(1);
		day.Summary.NotMarked.ShouldBe(1);

		// Payroll expects a mark for the group that works, so the day must be open for them.
		var before = await GetPayrollPreviewAsync(month, forceRefresh: true);
		before.Items.Single(x => x.EmployeeId == working).IssueCodes.ShouldContain(IssueCodes.PayrollDayCoverageRequired);
		var awayBefore = before.Items.Single(x => x.EmployeeId == away);
		awayBefore.IssueCodes.ShouldNotContain(IssueCodes.PayrollDayCoverageRequired);
		using (var marked = await SaveHolidayDayAsync(holiday, working, "PRESENT"))
			marked.StatusCode.ShouldBe(HttpStatusCode.OK, await marked.Content.ReadAsStringAsync());
		using (var closed = await SaveHolidayDayAsync(holiday, away, "PRESENT"))
			await closed.ShouldRejectAsync(HRErrorCodes.TakeAttendanceHolidayNotAllowed);
		using (var notHoliday = await SaveHolidayDayAsync(holiday, working, "PRESENT", "Exam duty"))
			await notHoliday.ShouldRejectAsync(HRErrorCodes.AttendanceHolidayWorkOnWorkingDay);

		using (var absent = await SaveHolidayDayAsync(holiday, away, "ABSENT", "Exam duty"))
			await absent.ShouldRejectAsync(HRErrorCodes.AttendanceHolidayWorkStatusInvalid);
		using (var worked = await SaveHolidayDayAsync(holiday, away, "PRESENT", " Exam duty "))
			worked.StatusCode.ShouldBe(HttpStatusCode.OK, await worked.Content.ReadAsStringAsync());
		(await ReadHolidayDayAsync(holiday, "HolidayAway")).Items.Single().HolidayWorkReason.ShouldBe("Exam duty");
		var register = await GetAndReadAsync<AttendanceRegisterResponse>(
			$"/api/hr/attendance/register?startDate={holiday:yyyy-MM-dd}&endDate={holiday:yyyy-MM-dd}&search=Holiday&maxResultCount=50");
		register.Items.Single(x => x.EmployeeId == away).WorkedOnHoliday.ShouldBeTrue();
		var open = register.Items.Single(x => x.EmployeeId == working);
		open.IsHoliday.ShouldBeFalse();
		open.CanEdit.ShouldBeTrue();
		var report = await ReadMonthlyAttendanceReportAsync(holiday, away);
		report[holiday.ToString("yyyy-MM-dd")]?.ToString().ShouldBe("Worked on holiday");

		var after = await GetPayrollPreviewAsync(month, forceRefresh: true);
		after.Items.Single(x => x.EmployeeId == working).IssueCodes.ShouldNotContain(IssueCodes.PayrollDayCoverageRequired);
		var awayAfter = after.Items.Single(x => x.EmployeeId == away);
		awayAfter.NetPay.ShouldBe(awayBefore.NetPay);
		awayAfter.PayableDays.ShouldBe(awayBefore.PayableDays);
		await ReviewAndLockPayrollAsync(working, month);
		await HolidayWorkEndsWhenTheDayBecomesAWorkingDayAsync(away, holiday);
	}

	private async Task HolidayWorkEndsWhenTheDayBecomesAWorkingDayAsync(Guid employeeId, DateOnly date)
	{
		await WithSchoolAsync(async services =>
		{
			var row = await services.GetRequiredService<IRepository<EmployeeAttendance, Guid>>()
				.GetAsync(x => x.EmployeeId == employeeId && x.AttendanceDate == date);
			var holidays = services.GetRequiredService<StaffHolidayReader>();
			await holidays.MarkEndedHolidayWorkAsync([row]);
			row.IsHolidayWork.ShouldBeTrue();
			await services.GetRequiredService<IRepository<WorkCalendarHoliday, Guid>>()
				.DeleteAsync(x => x.HolidayName == "Local festival" && x.FromDate == date, autoSave: true);
			await holidays.MarkEndedHolidayWorkAsync([row]);
			row.IsHolidayWork.ShouldBeFalse();
			row.HolidayWorkReason.ShouldBe("Exam duty");
		});
		var day = (await ReadHolidayDayAsync(date, "HolidayAway")).Items.Single();
		day.IsHoliday.ShouldBeFalse();
		day.HolidayWorkReason.ShouldBeNull();

		// A note can still be added, and saving it drops the holiday reason.
		using (var noted = await Client.PostAsJsonAsync($"{TakeAttendanceUrl}/save", new
		{
			attendanceDate = date.ToString("yyyy-MM-dd"),
			entries = new[] { new { employeeId, remarks = "Calendar corrected", inPunchEdit = new { operation = "keep" }, outPunchEdit = new { operation = "keep" } } }
		}, JsonOptions))
			noted.StatusCode.ShouldBe(HttpStatusCode.OK, await noted.Content.ReadAsStringAsync());
		await WithSchoolAsync(async services =>
		{
			var row = await services.GetRequiredService<IRepository<EmployeeAttendance, Guid>>()
				.GetAsync(x => x.EmployeeId == employeeId && x.AttendanceDate == date);
			row.HolidayWorkReason.ShouldBeNull();
			row.StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
			row.Remarks.ShouldBe("Calendar corrected");
		});
	}

	private async Task<Dictionary<string, object?>> ReadMonthlyAttendanceReportAsync(DateOnly date, Guid employeeId)
	{
		const string runs = "/api/hr/reports/runs";
		using var created = await Client.PostAsJsonAsync(runs, new HrReportCreateRunDto
		{
			TemplateId = "builtin:monthly-attendance", Revision = 1,
			Parameters = new() { Period = "custom", FromDate = date.AddDays(1 - date.Day), ToDate = date.AddDays(1 - date.Day).AddMonths(1).AddDays(-1), EmployeeIds = [employeeId] }
		}, JsonOptions);
		created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
		var run = (await created.Content.ReadFromJsonAsync<HrReportRunDto>(JsonOptions))!;
		using (var scope = Factory.Services.CreateScope())
			await scope.ServiceProvider.GetRequiredService<HrReportingDispatchJob>().ExecuteAsync(new());
		return (await GetAndReadAsync<HrReportResultPageDto>($"{runs}/{run.Id}/rows")).Rows.Single();
	}

	private Task<TakeAttendanceDayResponse> ReadHolidayDayAsync(DateOnly date, string search) =>
		GetAndReadAsync<TakeAttendanceDayResponse>($"{TakeAttendanceUrl}?attendanceDate={date:yyyy-MM-dd}&search={search}&maxResultCount=50");

	private Task<HttpResponseMessage> SaveHolidayDayAsync(DateOnly date, Guid employeeId, string statusWire, string? holidayWorkReason = null) =>
		Client.PostAsJsonAsync($"{TakeAttendanceUrl}/save", new
		{
			attendanceDate = date.ToString("yyyy-MM-dd"),
			entries = new[] { new { employeeId, statusWire, holidayWorkReason } }
		}, JsonOptions);

	private async Task<Guid> CreateHolidayStaffAsync(string name, DateTime joining, DateOnly holiday, bool dayOff)
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, name, dateOfJoining: joining);
		await AssignSalaryStructureAsync(employee.Id, name);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await WithSchoolAsync(async services =>
		{
			var school = Guid.Parse(TestAuthHandler.TestTenantId);
			var year = (await services.GetRequiredService<IAcademicYearRepository>().GetListAsync())
				.Single(x => x.StartDate <= joining && x.EndDate >= joining);
			var calendar = await services.GetRequiredService<IRepository<WorkCalendarPolicy, Guid>>().InsertAsync(new WorkCalendarPolicy(
				Guid.NewGuid(), school, year.Id, $"{name} calendar", HrPolicyStatus.Active, year.StartDate, year.EndDate,
				AttendanceWeeklyOffPattern.Sunday, null, WorkCalendarHolidaySyncMode.Snapshot));
			if (dayOff)
				await services.GetRequiredService<IRepository<WorkCalendarHoliday, Guid>>().InsertAsync(new WorkCalendarHoliday(
					Guid.NewGuid(), school, year.Id, calendar.Id, holiday, holiday, "Local festival",
					WorkCalendarHolidaySource.Manual, null, true, null));
			var attendance = await services.GetRequiredService<IRepository<AttendancePolicy, Guid>>().InsertAsync(new AttendancePolicy(
				Guid.NewGuid(), school, year.Id, calendar.Id, $"{name} attendance", HrPolicyStatus.Active, false,
				AttendanceCaptureMode.ManualStatus, 75, 50, 0, AttendanceMissingPunchBehavior.RequiresReview, true, 0, 0,
				AttendancePenaltyType.None, 0, false, 0, false, null, null, AttendanceHolidayWorkBehavior.CompOff, true));
			var payroll = await services.GetRequiredService<IRepository<PayrollPolicy, Guid>>().InsertAsync(new PayrollPolicy(
				Guid.NewGuid(), school, year.Id, calendar.Id, $"{name} payroll", HrPolicyStatus.Active, false,
				DayCalculationType.WorkingDays, null, null, SaturdayWorkPolicy.FullDay, []));
			await services.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>().InsertAsync(new HrPolicyAssignment(
				Guid.NewGuid(), school, year.Id, HrPolicyAssignmentTargetType.Employee, employee.Id.ToString("D"), name,
				attendance.Id, payroll.Id, null, joining, null, true, 100, "Shared holiday regression"));
			var marks = services.GetRequiredService<IRepository<EmployeeAttendance, Guid>>();
			for (var date = DateOnly.FromDateTime(joining); date.Month == joining.Month; date = date.AddDays(1))
				if (date != holiday)
					await marks.InsertAsync(new EmployeeAttendance
					{
						TenantId = school, EmployeeId = employee.Id, AttendanceDate = date,
						EducationMediumStageId = EmployeeTestHelper.DefaultMediumStageId,
						StatusType = EmployeeAttendanceStatusType.Present
					});
		});
		return employee.Id;
	}

	private Task PublishSchoolHolidayAsync(DateOnly date) => WithSchoolAsync(async services =>
	{
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var start = date.ToDateTime(TimeOnly.MinValue);
		var year = (await services.GetRequiredService<IAcademicYearRepository>().GetListAsync())
			.Single(x => x.StartDate <= start && x.EndDate >= start);
		var type = (await services.GetRequiredService<IRepository<HolidayType, Guid>>().GetListAsync()).First();
		await services.GetRequiredService<IRepository<Holiday, Guid>>().InsertAsync(
			Holiday.Create(school, year.Id, "Local festival", type.Id, date, date));
	});

	private async Task WithSchoolAsync(Func<IServiceProvider, Task> action)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		await action(scope.ServiceProvider);
		await unit.CompleteAsync();
	}
}
