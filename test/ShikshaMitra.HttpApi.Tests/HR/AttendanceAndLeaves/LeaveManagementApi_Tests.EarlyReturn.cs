using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveManagementApi_Tests
{
	private sealed record ApprovedLeave(Guid Id, Guid EmployeeId, DateOnly Start, DateOnly End, decimal Units, Guid PolicyId, Guid RuleId);

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Early_return_in_an_open_month_works_when_the_first_month_is_locked()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(admin);
		await LockPayrollMonthAsync(leave.EmployeeId, leave.Start);
		var returnDate = new DateOnly(leave.End.Year, leave.End.Month, 3);

		var result = await EndEarlyAsync(admin, leave.Id, returnDate);

		result.PreviousEndDate.ShouldBe(leave.End);
		result.CreditStatus.ShouldBe(nameof(LeaveCreditStatus.NotRequired));
		result.RestoredUnits.ShouldBeGreaterThan(0m);
		var detail = await ReadLeaveAsync(admin, leave.Id);
		detail.Status.ShouldBe("APPROVED");
		DateOnly.FromDateTime(detail.EndDate).ShouldBe(returnDate.AddDays(-1));
		detail.ApprovedLeaveUnits.ShouldBe(leave.Units - result.RestoredUnits);
		detail.EarlyReturn!.Reason.ShouldBe("Returned to work");
		(await ReadUsedDaysAsync(admin, leave)).ShouldBe(leave.Units - result.RestoredUnits);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Locked_days_stay_on_the_leave_until_a_second_person_approves_the_credit()
	{
		using var first = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		using var second = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(first);
		await LockPayrollMonthAsync(leave.EmployeeId, leave.Start);
		var returnDate = leave.Start.AddDays(1);
		var monthEnd = new DateOnly(leave.End.Year, leave.End.Month, 1).AddDays(-1);

		var recorded = await EndEarlyAsync(first, leave.Id, returnDate);

		recorded.CreditStatus.ShouldBe(nameof(LeaveCreditStatus.Pending));
		recorded.CreditUnits.ShouldBeGreaterThan(0m);
		recorded.RecordedByCurrentUser.ShouldBeTrue();
		DateOnly.FromDateTime((await ReadLeaveAsync(first, leave.Id)).EndDate).ShouldBe(monthEnd);
		(await ReadUsedDaysAsync(first, leave)).ShouldBe(leave.Units - recorded.RestoredUnits);
		var waiting = await first.GetFromJsonAsync<LeaveManagementListResponse>(
			$"{BaseUrl}?academicYearId={AcademicYearId}&employeeId={leave.EmployeeId}&creditPending=true", JsonOptions);
		waiting!.Items.ShouldHaveSingleItem().CreditPending.ShouldBeTrue();

		await ExpectStatusAsync(first.PatchAsJsonAsync($"{BaseUrl}/{leave.Id}/credit/approve",
			new LeaveCreditDecisionRequestDto(), JsonOptions), HttpStatusCode.Forbidden, HRErrorCodes.LeaveCreditSecondPersonRequired);
		await ExpectStatusAsync(first.PatchAsJsonAsync($"{BaseUrl}/{leave.Id}/end-early",
			NewEarlyReturn(returnDate), JsonOptions), HttpStatusCode.Conflict, HRErrorCodes.LeaveCreditAlreadyRecorded);

		using var approved = await second.PatchAsJsonAsync($"{BaseUrl}/{leave.Id}/credit/approve",
			new LeaveCreditDecisionRequestDto { Remarks = "Checked the register" }, JsonOptions);
		approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
		(await ReadUsedDaysAsync(second, leave)).ShouldBe(leave.Units - recorded.RestoredUnits - recorded.CreditUnits);
		var detail = await ReadLeaveAsync(second, leave.Id);
		DateOnly.FromDateTime(detail.EndDate).ShouldBe(monthEnd);
		detail.EarlyReturn!.CreditStatus.ShouldBe(nameof(LeaveCreditStatus.Approved));

		await ExpectStatusAsync(second.PatchAsJsonAsync($"{BaseUrl}/{leave.Id}/credit/approve",
			new LeaveCreditDecisionRequestDto(), JsonOptions), HttpStatusCode.Conflict, HRErrorCodes.LeaveCreditNotPending);
	}

	[Fact]
	public async Task Declined_credit_leaves_the_balance_unchanged()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(admin);
		await LockPayrollMonthAsync(leave.EmployeeId, leave.Start);
		await LockPayrollMonthAsync(leave.EmployeeId, leave.End);
		await using var notices = await Factory.UseHrNotificationsAsync();
		var recorded = await EndEarlyAsync(admin, leave.Id, leave.Start.AddDays(1));
		recorded.RestoredUnits.ShouldBe(0m);
		recorded.CreditStatus.ShouldBe(nameof(LeaveCreditStatus.Pending));

		using var declined = await admin.PatchAsJsonAsync($"{BaseUrl}/{leave.Id}/credit/decline",
			new LeaveCreditDecisionRequestDto { Remarks = "Recorded by mistake" }, JsonOptions);
		declined.StatusCode.ShouldBe(HttpStatusCode.OK, await declined.Content.ReadAsStringAsync());
		// Other tests share this school and record their own events, so read only this credit's.
		var creditId = Guid.Empty;
		await WithTenantAsync(async services => creditId =
			(await services.GetRequiredService<IRepository<EmployeeLeaveEarlyReturn, Guid>>().GetAsync(x => x.EmployeeLeaveId == leave.Id)).Id);
		(await Factory.ReadHrCapturesAsync(creditId)).Select(x => x.EventKey).ShouldBe(
			[HrNotificationEventKeys.LeaveCreditReviewRequested, HrNotificationEventKeys.LeaveCreditDeclined], ignoreOrder: true);

		(await ReadUsedDaysAsync(admin, leave)).ShouldBe(leave.Units);
		var detail = await ReadLeaveAsync(admin, leave.Id);
		DateOnly.FromDateTime(detail.EndDate).ShouldBe(leave.End);
		detail.EarlyReturn!.CreditStatus.ShouldBe(nameof(LeaveCreditStatus.Declined));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Early_return_is_refused_after_the_year_is_settled_or_outside_the_leave()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(admin);
		foreach (var date in new[] { leave.Start, leave.End.AddDays(1) })
			await ExpectLeaveErrorAsync(await admin.PatchAsJsonAsync($"{BaseUrl}/{leave.Id}/end-early", NewEarlyReturn(date), JsonOptions),
				HRErrorCodes.LeaveEarlyReturnDateInvalid);

		await WithTenantAsync(async services =>
		{
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
			var runs = services.GetRequiredService<IRepository<LeaveYearEndSettlementRun, Guid>>();
			// Another test in this shared school may already have started the year's settlement.
			var run = await runs.FirstOrDefaultAsync(x => x.AcademicYearId == AcademicYearId) ??
				await runs.InsertAsync(new(Guid.NewGuid(), tenant, AcademicYearId, null, DateTime.UtcNow), true);
			var item = new LeaveYearEndSettlementItem(Guid.NewGuid(), tenant, run.Id, AcademicYearId, null,
				leave.EmployeeId, leave.PolicyId, leave.RuleId);
			item.MarkFinalized(null);
			await services.GetRequiredService<IRepository<LeaveYearEndSettlementItem, Guid>>().InsertAsync(item, true);
		});
		await ExpectLeaveErrorAsync(await admin.PatchAsJsonAsync($"{BaseUrl}/{leave.Id}/end-early",
			NewEarlyReturn(leave.End), JsonOptions), HRErrorCodes.LeaveYearEndSettlementAlreadyFinalized);
		DateOnly.FromDateTime((await ReadLeaveAsync(admin, leave.Id)).EndDate).ShouldBe(leave.End);
	}

	private async Task<ApprovedLeave> SeedApprovedLeaveAcrossMonthsAsync(HttpClient admin)
	{
		var (yearStart, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var nextMonth = new DateTime(yearStart.Year, yearStart.Month, 1).AddMonths(2);
		var (start, end) = (nextMonth.AddDays(-4), nextMonth.AddDays(9));
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"EarlyReturn{Guid.NewGuid():N}", dateOfJoining: yearStart);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("EarlyReturn", allowNegativePaidBalance: true);
		await AssignLeavePolicyOverrideAsync(employee.Id, policy.Id, yearStart);
		var rule = policy.Rules.Single(x => x.PaidType == "Paid");
		var id = await SeedPendingLeaveRequestAsync(employee.Id, policy.Id, rule.Id, LeavePaidType.Paid, start, "Medical leave", endDate: end);
		using var approved = await ApprovePendingAsync(admin, id);
		approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
		return new(id, employee.Id, DateOnly.FromDateTime(start), DateOnly.FromDateTime(end),
			(await ReadLeaveAsync(admin, id)).ApprovedLeaveUnits, policy.Id, rule.Id);
	}

	private Task LockPayrollMonthAsync(Guid employeeId, DateOnly date) => WithTenantAsync(async services =>
	{
		var snapshot = new PayrollRunItemSnapshot(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId),
			date.ToString("yyyy-MM", CultureInfo.InvariantCulture), employeeId);
		snapshot.MarkLocked();
		await services.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>().InsertAsync(snapshot, true);
	});

	private async Task WithTenantAsync(Func<IServiceProvider, Task> action)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		await action(scope.ServiceProvider);
		await unit.CompleteAsync();
	}

	private static LeaveEndEarlyRequestDto NewEarlyReturn(DateOnly returnDate) =>
		new() { ReturnDate = returnDate, Reason = "Returned to work" };

	private async Task<LeaveEarlyReturnDto> EndEarlyAsync(HttpClient client, Guid id, DateOnly returnDate)
	{
		using var response = await client.PatchAsJsonAsync($"{BaseUrl}/{id}/end-early", NewEarlyReturn(returnDate), JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<LeaveEarlyReturnDto>(JsonOptions))!;
	}

	private async Task<LeaveRequestDetailsResponse> ReadLeaveAsync(HttpClient client, Guid id) =>
		(await client.GetFromJsonAsync<LeaveRequestDetailsResponse>($"{BaseUrl}/{id}", JsonOptions))!;

	private async Task<decimal> ReadUsedDaysAsync(HttpClient client, ApprovedLeave leave) =>
		(await client.GetFromJsonAsync<LeaveBalanceListDto>(
			$"{BaseUrl}/balances?academicYearId={AcademicYearId}&employeeId={leave.EmployeeId}", JsonOptions))!
		.Items.Single(x => x.PaidType == "Paid").UsedDays;

	private static async Task ExpectStatusAsync(Task<HttpResponseMessage> request, HttpStatusCode status, string error)
	{
		using var response = await request;
		var body = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(status, body);
		body.ShouldContain(error);
	}
}
