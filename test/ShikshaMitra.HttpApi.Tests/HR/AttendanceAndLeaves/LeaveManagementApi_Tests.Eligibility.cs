using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveManagementApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Historical_timed_leave_uses_the_same_school_dates_in_the_list_details_and_calendar()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var day = SecondWeekMonday(start);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LeaveReads", dateOfJoining: start, factory: Factory);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("LeaveReads");
		var rule = policy.Rules.Single(item => item.PaidType == "Unpaid");
		var id = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, LeavePaidType.Unpaid,
			day.AddHours(13), "Historical timed range", endDate: day.AddDays(1).AddHours(16));

		var details = await admin.GetFromJsonAsync<LeaveRequestDetailsResponse>($"{BaseUrl}/{id}", JsonOptions);
		var list = await admin.GetFromJsonAsync<LeaveManagementListResponse>(
			$"{BaseUrl}?academicYearId={AcademicYearId}&leavePolicyId={policy.Id}", JsonOptions);
		var calendar = await admin.GetFromJsonAsync<LeaveManagementCalendarResultDto>(
			$"{BaseUrl}/calendar?academicYearId={AcademicYearId}&rangeStart={day:yyyy-MM-dd}" +
			$"&rangeEnd={day:yyyy-MM-dd}&leavePolicyId={policy.Id}", JsonOptions);
		var listed = list!.Items.Single(item => item.Id == id);
		var visible = calendar!.Items.Single(item => item.Id == id);
		visible.StartDate.ShouldBe(day);
		visible.EndDate.ShouldBe(day.AddDays(1));
		details!.StartDate.ShouldBe(visible.StartDate);
		details.EndDate.ShouldBe(visible.EndDate);
		listed.StartDate.ShouldBe(visible.StartDate);
		listed.EndDate.ShouldBe(visible.EndDate);
		await ExpectLeaveErrorAsync(
			await SubmitLeaveAsync(admin, employee.Id, day.AddDays(-1), day.AddDays(2)), HRErrorCodes.LeaveOverlap);
		await ExpectLeaveErrorAsync(
			await SubmitLeaveAsync(admin, employee.Id, day.AddDays(1), day.AddDays(1), "T23:45:00-07:00"),
			HRErrorCodes.LeaveOverlap);
		using var adjacent = await SubmitLeaveAsync(admin, employee.Id, day.AddDays(2), day.AddDays(2), "T00:15:00+05:30");
		adjacent.StatusCode.ShouldBe(HttpStatusCode.Created, await adjacent.Content.ReadAsStringAsync());
	}

	[Theory]
	[InlineData(LeavePaidType.Paid, true)]
	[InlineData(LeavePaidType.Paid, false)]
	[InlineData(LeavePaidType.Unpaid, true)]
	[InlineData(LeavePaidType.Unpaid, false)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Overlapping_historical_requests_require_rejection_before_one_can_consume_balance(
		LeavePaidType type, bool keepTimed)
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var day = SecondWeekMonday(start);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LeaveLedger", dateOfJoining: start, factory: Factory);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("LeaveLedger");
		await AssignLeavePolicyOverrideAsync(employee.Id, policy.Id, start);
		var rule = policy.Rules.Single(item => item.PaidType == type.ToString());
		var timed = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, type,
			day.AddHours(13), "Historical timed leave");
		await ExpectLeaveErrorAsync(await SubmitLeaveAsync(admin, employee.Id, day, day), HRErrorCodes.LeaveOverlap);

		var midnight = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, type,
			day, "Historical date-only leave");
		var (keep, reject) = keepTimed ? (timed, midnight) : (midnight, timed);
		await ExpectLeaveErrorAsync(await ApprovePendingAsync(admin, keep), HRErrorCodes.LeaveOverlap);
		await ExpectLeaveErrorAsync(await ApprovePendingAsync(admin, reject), HRErrorCodes.LeaveOverlap);
		var before = await BalanceAsync();
		before.UsedDays.ShouldBe(0m);
		using var rejected = await admin.PatchAsJsonAsync($"{BaseUrl}/{reject}/reject",
			new LeaveRejectionRequestDto { Remarks = "Duplicate school date" }, JsonOptions);
		rejected.StatusCode.ShouldBe(HttpStatusCode.OK, await rejected.Content.ReadAsStringAsync());
		using var approved = await ApprovePendingAsync(admin, keep);
		approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
		await ExpectLeaveErrorAsync(await SubmitLeaveAsync(admin, employee.Id, day, day), HRErrorCodes.LeaveOverlap);
		var balance = await BalanceAsync();
		balance.UsedDays.ShouldBe(1m);
		balance.PendingDays.ShouldBe(0m);
		balance.RemainingDays.ShouldBe(before.RemainingDays - 1m);

		var pending = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, type,
			keepTimed ? day : day.AddHours(13), "Duplicate of an approved request");
		await ExpectLeaveErrorAsync(await ApprovePendingAsync(admin, pending), HRErrorCodes.LeaveOverlap);
		var after = await BalanceAsync();
		after.UsedDays.ShouldBe(1m);
		after.RemainingDays.ShouldBe(balance.RemainingDays);

		async Task<LeaveBalanceItemDto> BalanceAsync()
		{
			var url = $"{BaseUrl}/balances?academicYearId={AcademicYearId}&employeeId={employee.Id}";
			var balances = await admin.GetFromJsonAsync<LeaveBalanceListDto>(url, JsonOptions);
			return balances!.Items.Single(item => item.LeavePolicyRuleId == rule.Id);
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Unlimited_auto_approval_must_respect_joining_day_and_reject_spanning_requests()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var joined = SecondWeekMonday(start).AddDays(1);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LeaveJoin", dateOfJoining: joined, factory: Factory);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("LeaveJoin", unpaidRequiresApproval: false, allowNegativePaidBalance: true);
		await AssignLeavePolicyOverrideAsync(employee.Id, policy.Id, start);

		var before = joined.AddDays(-1);
		await ExpectLeaveErrorAsync(await SubmitLeaveAsync(admin, employee.Id, before, before), HRErrorCodes.LeaveOutsideEmployment);
		await ExpectLeaveErrorAsync(await SubmitLeaveAsync(admin, employee.Id, before, joined), HRErrorCodes.LeaveOutsideEmployment);
		await ExpectLeaveErrorAsync(await SubmitLeaveAsync(admin, employee.Id, before, joined, paidType: "Paid"), HRErrorCodes.LeaveOutsideEmployment);
		var paidRule = policy.Rules.Single(item => item.PaidType == "Paid");
		var pending = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, paidRule.Id,
			LeavePaidType.Paid, joined.AddDays(-1), "Before joining with negative balance allowed");
		await ExpectLeaveErrorAsync(await ApprovePendingAsync(admin, pending), HRErrorCodes.LeaveOutsideEmployment);
		using var valid = await SubmitLeaveAsync(admin, employee.Id, joined, joined);
		valid.StatusCode.ShouldBe(HttpStatusCode.Created, await valid.Content.ReadAsStringAsync());
		(await valid.Content.ReadFromJsonAsync<LeaveRequestCreatedResponse>(JsonOptions))!.Status.ShouldBe("APPROVED");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Approval_must_check_the_entire_employment_window_including_the_final_day()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var joined = SecondWeekMonday(start).AddDays(1);
		var last = joined.AddDays(7);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LeaveExit", dateOfJoining: joined, factory: Factory);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("LeaveExit");
		var rule = policy.Rules.Single(item => item.PaidType == "Unpaid");
		Task<Guid> SeedAsync(DateTime from, DateTime to) => SeedPendingLeaveRequestAsync(
			employee.Id, policy.Id, rule.Id, LeavePaidType.Unpaid, from, "Check employment dates", endDate: to);

		var early = await SeedAsync(joined.AddDays(-1), joined);
		await ExpectLeaveErrorAsync(await ApprovePendingAsync(admin, early), HRErrorCodes.LeaveOutsideEmployment);
		var sunday = joined.AddDays(5);
		var nonWorking = await SeedAsync(sunday, sunday);
		await ExpectLeaveErrorAsync(await ApprovePendingAsync(admin, nonWorking), HRErrorCodes.LeaveNoBusinessDaysInRange);
		var unchanged = await admin.GetFromJsonAsync<LeaveRequestDetailsResponse>($"{BaseUrl}/{nonWorking}", JsonOptions);
		unchanged!.Status.ShouldBe("PENDING");
		unchanged.ApprovedLeaveUnits.ShouldBe(0m);
		var final = await SeedAsync(last, last);
		var spanning = await SeedAsync(last.AddDays(-1), last.AddDays(1));
		var late = await SeedAsync(last.AddDays(2), last.AddDays(2));
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var manager = scope.ServiceProvider.GetRequiredService<EmployeeManager>();
			var updated = await manager.UpdateEmployeeStatusAsync(employee.Id, EmployeeStatusType.Left,
				"End of contract", DateOnly.FromDateTime(last));
			await scope.ServiceProvider.GetRequiredService<IEmployeeRepository>().UpdateAsync(updated, autoSave: true);
			await unit.CompleteAsync();
		}

		await ExpectLeaveErrorAsync(await ApprovePendingAsync(admin, late), HRErrorCodes.LeaveOutsideEmployment);
		await ExpectLeaveErrorAsync(await ApprovePendingAsync(admin, spanning), HRErrorCodes.LeaveOutsideEmployment);
		using var rejected = await admin.PatchAsJsonAsync($"{BaseUrl}/{spanning}/reject",
			new LeaveRejectionRequestDto { Remarks = "Outside employment" }, JsonOptions);
		rejected.StatusCode.ShouldBe(HttpStatusCode.OK, await rejected.Content.ReadAsStringAsync());
		using var approved = await ApprovePendingAsync(admin, final);
		approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
	}

	private static DateTime SecondWeekMonday(DateTime start) =>
		Enumerable.Range(7, 7).Select(offset => start.AddDays(offset)).First(day => day.DayOfWeek == DayOfWeek.Monday);
}
