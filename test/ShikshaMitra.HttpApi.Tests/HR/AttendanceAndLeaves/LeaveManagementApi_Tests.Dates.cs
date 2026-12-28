using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveManagementApi_Tests
{
	[Theory]
	[InlineData("", "T13:00:00")]
	[InlineData("T00:15:00+05:30", "")]
	[InlineData("T23:45:00-05:00", "T09:00:00")]
	public async Task Leave_overlap_uses_the_submitted_school_date(string firstClock, string secondClock)
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var date = FirstNonSunday(start.AddDays(8));
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "ClockLeave", dateOfJoining: start);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		using var first = await SubmitLeaveAsync(admin, employee.Id, date, date, firstClock);
		first.StatusCode.ShouldBe(HttpStatusCode.Created, await first.Content.ReadAsStringAsync());
		var created = await first.Content.ReadFromJsonAsync<LeaveRequestCreatedResponse>(JsonOptions);
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		var leave = await scope.ServiceProvider.GetRequiredService<IRepository<EmployeeLeave, Guid>>().GetAsync(created!.Id);
		leave.StartDateOnly.ShouldBe(DateOnly.FromDateTime(date));
		leave.StartDate.ShouldBe(new DateTimeOffset(date.Date, TimeSpan.Zero));
		leave.EndDate.ShouldBe(leave.StartDate);
		await ExpectLeaveErrorAsync(await SubmitLeaveAsync(admin, employee.Id, date, date, secondClock), HRErrorCodes.LeaveOverlap);
		await ExpectLeaveErrorAsync(await SubmitLeaveAsync(admin, employee.Id, date.AddDays(-1), date), HRErrorCodes.LeaveOverlap);
		await ExpectLeaveErrorAsync(await SubmitLeaveAsync(admin, employee.Id, date, date.AddDays(1)), HRErrorCodes.LeaveOverlap);
	}

	[Fact]
	public async Task Unpaid_leave_requires_employment_for_the_entire_range_including_approval()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var joining = FirstNonSunday(start.AddDays(8));
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "JoiningLeave", dateOfJoining: joining);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var before = joining.AddDays(-1);
		await ExpectLeaveErrorAsync(await SubmitLeaveAsync(admin, employee.Id, before, before), HRErrorCodes.LeaveOutsideEmployment);
		await ExpectLeaveErrorAsync(await SubmitLeaveAsync(admin, employee.Id, before, joining), HRErrorCodes.LeaveOutsideEmployment);
		using var allowed = await SubmitLeaveAsync(admin, employee.Id, joining, joining);
		allowed.StatusCode.ShouldBe(HttpStatusCode.Created, await allowed.Content.ReadAsStringAsync());

		var policy = await CreateLeavePolicyFixtureAsync("Joining");
		var rule = policy.Rules.Single(x => x.PaidType == "Unpaid");
		var earlier = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, LeavePaidType.Unpaid,
			joining.AddDays(-7), "Legacy pre-joining leave");
		await ExpectLeaveErrorAsync(await ApprovePendingAsync(admin, earlier), HRErrorCodes.LeaveOutsideEmployment);
	}

	[Fact]
	public async Task Approval_includes_the_last_working_day_and_rejects_a_range_extending_beyond_it()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var last = FirstNonSunday(start.AddDays(15));
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LeavingStaff", dateOfJoining: start);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("Leaving");
		var rule = policy.Rules.Single(x => x.PaidType == "Unpaid");
		var onLastDay = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id,
			LeavePaidType.Unpaid, last, "Last working day");
		var later = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id,
			LeavePaidType.Unpaid, last.AddDays(7), "After leaving");
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var end = DateOnly.FromDateTime(last);
			var record = await services.GetRequiredService<EmployeeManager>().UpdateEmployeeStatusAsync(
				employee.Id, EmployeeStatusType.Left, "Employment ended", end);
			await services.GetRequiredService<IEmployeeRepository>().UpdateAsync(record);
			Should.Throw<Volo.Abp.BusinessException>(() =>
				LeaveValidationService.EnsureWithinEmployment(record, end.AddDays(-1), end.AddDays(1)))
				.Code.ShouldBe(HRErrorCodes.LeaveOutsideEmployment);
			await unit.CompleteAsync();
		}
		await ExpectLeaveErrorAsync(await ApprovePendingAsync(admin, later), HRErrorCodes.LeaveOutsideEmployment);
		using var valid = await ApprovePendingAsync(admin, onLastDay);
		valid.StatusCode.ShouldBe(HttpStatusCode.OK, await valid.Content.ReadAsStringAsync());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Approval_rechecks_existing_overlaps_in_either_order(bool reverse)
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var date = FirstNonSunday(start.AddDays(8));
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LegacyOverlap", dateOfJoining: start);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("Overlap");
		var rule = policy.Rules.Single(x => x.PaidType == "Unpaid");
		var one = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, LeavePaidType.Unpaid, date, "First pending leave");
		var two = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, LeavePaidType.Unpaid, date, "Second pending leave");
		await ExpectLeaveErrorAsync(await ApprovePendingAsync(admin, reverse ? two : one), HRErrorCodes.LeaveOverlap);
		await ExpectLeaveErrorAsync(await ApprovePendingAsync(admin, reverse ? one : two), HRErrorCodes.LeaveOverlap);
	}

	private Task<HttpResponseMessage> ApprovePendingAsync(HttpClient admin, Guid id) =>
		admin.PatchAsJsonAsync($"{BaseUrl}/{id}/approve", new LeaveApprovalRequestDto { Remarks = "Approved by admin" }, JsonOptions);

	private async Task<HttpResponseMessage> SubmitLeaveAsync(
		HttpClient admin, Guid employeeId, DateTime start, DateTime end, string clock = "", string paidType = "Unpaid",
		DateOnly? confirmedWorkedDate = null)
	{
		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(employeeId.ToString()), "forEmployeeId");
		form.Add(new StringContent(paidType), "paidType");
		form.Add(new StringContent(start.ToString("yyyy-MM-dd") + clock), "startDate");
		form.Add(new StringContent(end.ToString("yyyy-MM-dd") + clock), "endDate");
		form.Add(new StringContent("Synthetic school leave"), "reason");
		if (confirmedWorkedDate is { } worked) form.Add(new StringContent(worked.ToString("yyyy-MM-dd")), "confirmedWorkedDates");
		return await admin.PostAsync($"{BaseUrl}?academicYearId={AcademicYearId}", form);
	}

	private static async Task ExpectLeaveErrorAsync(HttpResponseMessage response, string error)
	{
		using (response)
		{
			var body = await response.Content.ReadAsStringAsync();
			response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
			JsonSerializer.Deserialize<JsonElement>(body).GetProperty("errorCode").GetString().ShouldBe(error);
		}
	}
}
