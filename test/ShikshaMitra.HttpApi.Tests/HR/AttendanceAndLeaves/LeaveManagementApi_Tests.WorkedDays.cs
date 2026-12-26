using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveManagementApi_Tests
{
	private const string WorkedDaysError = "HR:Leave:WorkedDaysConfirmationRequired";

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Unpaid_leave_on_a_worked_day_is_approved_only_after_confirming_that_day()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var monday = SecondWeekMonday(start);
		var worked = DateOnly.FromDateTime(monday.AddDays(1));
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "WorkedLeave", dateOfJoining: start);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("Worked");
		await AssignLeavePolicyOverrideAsync(employee.Id, policy.Id, start);
		using var submitted = await SubmitLeaveAsync(admin, employee.Id, monday, monday.AddDays(2));
		var id = (await submitted.Content.ReadFromJsonAsync<LeaveRequestCreatedResponse>(JsonOptions))!.Id;
		await SeedAttendanceDayAsync(employee.Id, worked);

		await ExpectWorkedDaysAsync(await ApprovePendingAsync(admin, id), worked);
		await ExpectWorkedDaysAsync(await ConfirmAsync(worked.AddDays(1)), worked);
		(await ReadLeaveAsync(admin, id)).Status.ShouldBe("PENDING");

		using var approved = await ConfirmAsync(worked);
		approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());

		Task<HttpResponseMessage> ConfirmAsync(DateOnly date) => admin.PatchAsJsonAsync($"{BaseUrl}/{id}/approve",
			new { remarks = "Synthetic approval", confirmedWorkedDates = new[] { date } }, JsonOptions);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Unpaid_leave_that_needs_no_approval_also_asks_before_removing_worked_pay()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var monday = SecondWeekMonday(start);
		var worked = DateOnly.FromDateTime(monday);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "WorkedAutoLeave", dateOfJoining: start);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("WorkedAuto", unpaidRequiresApproval: false);
		await AssignLeavePolicyOverrideAsync(employee.Id, policy.Id, start);
		await SeedAttendanceDayAsync(employee.Id, worked);

		await ExpectWorkedDaysAsync(await SubmitLeaveAsync(admin, employee.Id, monday, monday), worked);
		using var confirmed = await SubmitLeaveAsync(admin, employee.Id, monday, monday, confirmedWorkedDate: worked);
		confirmed.StatusCode.ShouldBe(HttpStatusCode.Created, await confirmed.Content.ReadAsStringAsync());
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Paid_leave_and_marks_outside_working_days_need_no_confirmation()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var monday = SecondWeekMonday(start);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "WorkedPaidLeave", dateOfJoining: start);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("WorkedPaid", allowNegativePaidBalance: true);
		var paid = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id,
			policy.Rules.Single(x => x.PaidType == "Paid").Id, LeavePaidType.Paid, monday, "Paid leave on a worked day");
		await SeedAttendanceDayAsync(employee.Id, DateOnly.FromDateTime(monday));
		using (var approved = await ApprovePendingAsync(admin, paid))
			approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());

		await AssignLeavePolicyOverrideAsync(employee.Id, policy.Id, start);
		using var submitted = await SubmitLeaveAsync(admin, employee.Id, monday.AddDays(4), monday.AddDays(7));
		var id = (await submitted.Content.ReadFromJsonAsync<LeaveRequestCreatedResponse>(JsonOptions))!.Id;
		await SeedAttendanceDayAsync(employee.Id, DateOnly.FromDateTime(monday.AddDays(6)));
		using var weekend = await ApprovePendingAsync(admin, id);
		weekend.StatusCode.ShouldBe(HttpStatusCode.OK, await weekend.Content.ReadAsStringAsync());
	}

	private static async Task ExpectWorkedDaysAsync(HttpResponseMessage response, params DateOnly[] dates)
	{
		using (response)
		{
			var body = await response.Content.ReadAsStringAsync();
			response.StatusCode.ShouldBe(HttpStatusCode.Conflict, body);
			var problem = JsonSerializer.Deserialize<JsonElement>(body);
			problem.GetProperty("errorCode").GetString().ShouldBe(WorkedDaysError);
			problem.GetProperty("detail").GetString()!.ShouldContain("Unpaid leave removes the pay");
			problem.GetProperty("data").GetProperty("workedDates").EnumerateArray().Select(x => x.GetString())
				.ShouldBe(dates.Select(x => x.ToString("yyyy-MM-dd")));
		}
	}
}
