using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees.Status;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveManagementApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Exit_shows_later_records_then_shortens_and_cancels_leave_after_the_last_day()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(admin);
		var later = await SeedPendingLeaveRequestAsync(leave.EmployeeId, leave.PolicyId, leave.RuleId, LeavePaidType.Paid,
			leave.End.AddDays(5).ToDateTime(TimeOnly.MinValue), "Family event", endDate: leave.End.AddDays(6).ToDateTime(TimeOnly.MinValue));
		var lastDay = leave.Start.AddDays(1);
		await SeedAttendanceDayAsync(leave.EmployeeId, leave.End.AddDays(2));

		var impact = await ReadExitImpactAsync(admin, leave.EmployeeId, lastDay);

		impact.AttendanceAfterLastDayCount.ShouldBe(1);
		impact.FirstAttendanceAfterLastDay.ShouldBe(leave.End.AddDays(2));
		impact.Leaves.Select(x => (x.StartDate, x.Action)).ShouldBe([(leave.Start, "SHORTEN"), (leave.End.AddDays(5), "CANCEL")]);
		DateOnly.FromDateTime((await ReadLeaveAsync(admin, leave.Id)).EndDate).ShouldBe(leave.End);

		await ExitAsync(admin, leave.EmployeeId, lastDay);

		var kept = await ReadLeaveAsync(admin, leave.Id);
		kept.Status.ShouldBe("APPROVED");
		DateOnly.FromDateTime(kept.EndDate).ShouldBe(lastDay);
		kept.ApprovedLeaveUnits.ShouldBeLessThan(leave.Units);
		(await ReadLeaveAsync(admin, later)).Status.ShouldBe("CANCELLED");
		(await ReadExitImpactAsync(admin, leave.EmployeeId, lastDay)).AttendanceAfterLastDayCount.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Exit_keeps_leave_days_payroll_used_until_a_second_person_decides()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(admin);
		await LockPayrollMonthAsync(leave.EmployeeId, leave.Start);
		await LockPayrollMonthAsync(leave.EmployeeId, leave.End);
		var lastDay = leave.Start.AddDays(-1);
		(await ReadExitImpactAsync(admin, leave.EmployeeId, lastDay)).Leaves.Single().Action.ShouldBe("CREDIT_REVIEW");

		await ExitAsync(admin, leave.EmployeeId, lastDay);

		var detail = await ReadLeaveAsync(admin, leave.Id);
		DateOnly.FromDateTime(detail.EndDate).ShouldBe(leave.End);
		detail.EarlyReturn!.CreditStatus.ShouldBe(nameof(LeaveCreditStatus.Pending));
		(await ReadUsedDaysAsync(admin, leave)).ShouldBe(leave.Units);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Changing_or_undoing_an_exit_reverses_the_leave_credit_it_created()
	{
		using var first = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		using var second = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(first);
		await LockPayrollMonthAsync(leave.EmployeeId, leave.Start);
		await LockPayrollMonthAsync(leave.EmployeeId, leave.End);
		await ExitAsync(first, leave.EmployeeId, leave.Start.AddDays(-1));
		await ApproveCreditAsync();
		(await ReadUsedDaysAsync(first, leave)).ShouldBe(0m);
		var later = leave.Start.AddDays(2);
		(await ReadExitImpactAsync(first, leave.EmployeeId, later)).Leaves.Single().Action.ShouldBe("CREDIT_REVIEW");

		var changed = await ReadCorrectionAsync(RequestExitCorrectionAsync(first, leave.EmployeeId, later));
		await ReadCorrectionAsync(DecideExitCorrectionAsync(second, leave.EmployeeId, changed.Id, true));

		// The first credit no longer counts, and the later date asks for its own smaller credit.
		(await ReadUsedDaysAsync(first, leave)).ShouldBe(leave.Units);
		var pending = (await ReadLeaveAsync(first, leave.Id)).EarlyReturn!;
		pending.CreditStatus.ShouldBe(nameof(LeaveCreditStatus.Pending));
		pending.CreditUnits.ShouldBeInRange(1m, leave.Units - 1m);
		var undone = await ReadCorrectionAsync(RequestExitCorrectionAsync(first, leave.EmployeeId, null));
		await ReadCorrectionAsync(DecideExitCorrectionAsync(second, leave.EmployeeId, undone.Id, true));

		(await ReadUsedDaysAsync(first, leave)).ShouldBe(leave.Units);
		(await ReadLeaveAsync(first, leave.Id)).EarlyReturn!.CreditStatus.ShouldBe(nameof(LeaveCreditStatus.Reversed));
		await ExpectStatusAsync(second.PatchAsJsonAsync($"{BaseUrl}/{leave.Id}/credit/approve",
			new LeaveCreditDecisionRequestDto(), JsonOptions), HttpStatusCode.Conflict, HRErrorCodes.LeaveCreditNotPending);

		async Task ApproveCreditAsync()
		{
			using var approved = await second.PatchAsJsonAsync($"{BaseUrl}/{leave.Id}/credit/approve", new LeaveCreditDecisionRequestDto(), JsonOptions);
			approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task A_returning_person_cannot_approve_with_one_login_what_they_started_with_another()
	{
		var formerLogin = await Factory.SeedVerifiedLeaveAdminAsync();
		var currentLogin = await Factory.SeedVerifiedLeaveAdminAsync();
		using var former = CreateClientAs(formerLogin);
		using var current = CreateClientAs(currentLogin);
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(former);
		var own = await SeedApprovedLeaveAcrossMonthsAsync(former);
		var returned = await SeedApprovedLeaveAcrossMonthsAsync(former);
		await LinkPeriodsAsync((own.EmployeeId, formerLogin), (returned.EmployeeId, currentLogin));

		await LockPayrollMonthAsync(leave.EmployeeId, leave.Start);
		await EndEarlyAsync(former, leave.Id, leave.Start.AddDays(1));
		await ExpectStatusAsync(current.PatchAsJsonAsync($"{BaseUrl}/{leave.Id}/credit/approve",
			new LeaveCreditDecisionRequestDto(), JsonOptions), HttpStatusCode.Forbidden, HRErrorCodes.LeaveCreditSecondPersonRequired);
		await ExitAsync(former, leave.EmployeeId, leave.End.AddDays(3));
		var request = await ReadCorrectionAsync(RequestExitCorrectionAsync(former, leave.EmployeeId, leave.End.AddDays(2)));
		await ExpectStatusAsync(DecideExitCorrectionAsync(current, leave.EmployeeId, request.Id, true),
			HttpStatusCode.Forbidden, HRErrorCodes.ExitCorrectionSecondPersonRequired);

		// The leave of an earlier period is still their own.
		using var ownLeave = await current.PatchAsJsonAsync($"{BaseUrl}/{own.Id}/end-early", NewEarlyReturn(own.End), JsonOptions);
		ownLeave.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	private Task LinkPeriodsAsync((Guid Employee, Guid Login) earlier, (Guid Employee, Guid Login) later) => WithTenantAsync(async services =>
	{
		var employees = services.GetRequiredService<IEmployeeRepository>();
		var first = await employees.GetAsync(earlier.Employee);
		Set(first, nameof(Employee.UserId), earlier.Login);
		Set(first, nameof(Employee.HasSubsequentEmployment), true);
		var second = await employees.GetAsync(later.Employee);
		Set(second, nameof(Employee.UserId), later.Login);
		Set(second, nameof(Employee.PreviousEmploymentId), earlier.Employee);
		await employees.UpdateManyAsync([first, second], true);
		static void Set(Employee employee, string property, object value) => typeof(Employee).GetProperty(property)!.SetValue(employee, value);
	});

	[Fact]
	public async Task Undoing_an_exit_before_activation_returns_the_person_to_waiting()
	{
		using var first = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		using var second = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"Waiting{Guid.NewGuid():N}", dateOfJoining: DateTime.UtcNow.Date.AddDays(-20));
		(await ReadEmployeeAsync(employee.Id)).EmployeeStatusType.ShouldBe(EmployeeStatusType.Inactive);
		await ExitAsync(first, employee.Id, EmployeeTestHelper.SchoolToday.AddDays(-2));

		var request = await ReadCorrectionAsync(RequestExitCorrectionAsync(first, employee.Id, null));
		await ReadCorrectionAsync(DecideExitCorrectionAsync(second, employee.Id, request.Id, true));

		(await ReadEmployeeAsync(employee.Id)).EmployeeStatusType.ShouldBe(EmployeeStatusType.Inactive);
		(await ReadLatestCorrectionAsync(first, employee.Id)).SignInOff.ShouldBeFalse();
		await ExpectStatusAsync(first.PostAsync($"/api/employees/{employee.Id}/exit-corrections/restore-sign-in", null),
			HttpStatusCode.Conflict, HRErrorCodes.ExitCorrectionOutdated);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Exit_date_changes_only_after_a_second_person_approves_and_keeps_the_original_entry()
	{
		using var first = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		using var second = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(first);
		var recorded = leave.End.AddDays(3);
		var corrected = leave.Start.AddDays(2);
		await ExpectStatusAsync(RequestExitCorrectionAsync(first, leave.EmployeeId, corrected),
			HttpStatusCode.BadRequest, HRErrorCodes.ExitCorrectionRequiresExit);
		await ExitAsync(first, leave.EmployeeId, recorded);
		await ExpectStatusAsync(RequestExitCorrectionAsync(first, leave.EmployeeId, recorded),
			HttpStatusCode.BadRequest, HRErrorCodes.ExitCorrectionDateUnchanged);
		await ExpectStatusAsync(RequestExitCorrectionAsync(first, leave.EmployeeId, EmployeeTestHelper.SchoolToday.AddDays(2)),
			HttpStatusCode.BadRequest, HRErrorCodes.EmployeeStatusFutureEffectiveDate);
		await ExpectStatusAsync(RequestExitCorrectionAsync(first, leave.EmployeeId, corrected, reason: " "),
			HttpStatusCode.BadRequest, HRErrorCodes.ExitCorrectionReasonRequired);

		var request = await ReadCorrectionAsync(RequestExitCorrectionAsync(first, leave.EmployeeId, corrected));

		request.Status.ShouldBe(EmployeeExitCorrectionStatus.Pending);
		(await ReadEmployeeAsync(leave.EmployeeId)).StatusEffectiveDate.ShouldBe(recorded);
		await ExpectStatusAsync(RequestExitCorrectionAsync(second, leave.EmployeeId, corrected),
			HttpStatusCode.Conflict, HRErrorCodes.ExitCorrectionPending);
		await ExpectStatusAsync(DecideExitCorrectionAsync(first, leave.EmployeeId, request.Id, true),
			HttpStatusCode.Forbidden, HRErrorCodes.ExitCorrectionSecondPersonRequired);
		using (var withoutLock = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync()))
		{
			withoutLock.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
				ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View);
			using var denied = await DecideExitCorrectionAsync(withoutLock, leave.EmployeeId, request.Id, true);
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}

		(await ReadCorrectionAsync(DecideExitCorrectionAsync(second, leave.EmployeeId, request.Id, true)))
			.Status.ShouldBe(EmployeeExitCorrectionStatus.Approved);

		(await ReadEmployeeAsync(leave.EmployeeId)).StatusEffectiveDate.ShouldBe(corrected);
		DateOnly.FromDateTime((await ReadLeaveAsync(first, leave.Id)).EndDate).ShouldBe(corrected);
		var exits = (await ReadBookAsync(first, leave.EmployeeId)).Entries.Where(x => x.Type == StaffServiceEventType.Exit).ToList();
		exits.Count.ShouldBe(2);
		var original = exits.Single(x => x.Superseded);
		original.EffectiveDate.ShouldBe(recorded);
		var current = exits.Single(x => !x.Superseded);
		current.EffectiveDate.ShouldBe(corrected);
		current.CorrectsEntryId.ShouldBe(original.Id);
		current.CorrectionReason.ShouldBe("Wrong date entered");
		await ExpectStatusAsync(DecideExitCorrectionAsync(second, leave.EmployeeId, request.Id, true),
			HttpStatusCode.Conflict, HRErrorCodes.ExitCorrectionNotPending);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Undone_exit_returns_the_person_to_active_with_the_login_still_off()
	{
		using var first = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		using var second = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(first);
		var lastDay = leave.End.AddDays(3);
		await ExitAsync(first, leave.EmployeeId, lastDay);

		await using var notices = await Factory.UseHrNotificationsAsync();
		var withdrawn = await ReadCorrectionAsync(RequestExitCorrectionAsync(first, leave.EmployeeId, null));
		(await ReadCorrectionAsync(DecideExitCorrectionAsync(first, leave.EmployeeId, withdrawn.Id, false)))
			.Status.ShouldBe(EmployeeExitCorrectionStatus.Declined);
		(await ReadEmployeeAsync(leave.EmployeeId)).EmployeeStatusType.ShouldBe(EmployeeStatusType.Left);

		var request = await ReadCorrectionAsync(RequestExitCorrectionAsync(first, leave.EmployeeId, null));
		await ReadCorrectionAsync(DecideExitCorrectionAsync(second, leave.EmployeeId, request.Id, true));

		// Withdrawing their own request tells the requester nothing new.
		(await Factory.ReadHrCapturesAsync(withdrawn.Id)).ShouldAllBe(x => x.EventKey == HrNotificationEventKeys.ExitCorrectionRequested);
		(await Factory.ReadHrCapturesAsync(request.Id)).Select(x => x.EventKey).ShouldBe(
			[HrNotificationEventKeys.ExitCorrectionRequested, HrNotificationEventKeys.ExitCorrectionDecided], ignoreOrder: true);
		var employee = await ReadEmployeeAsync(leave.EmployeeId);
		employee.EmployeeStatusType.ShouldBe(EmployeeStatusType.Active);
		employee.StatusEffectiveDate.ShouldBeNull();
		await WithTenantAsync(async services =>
			(await services.GetRequiredService<IIdentityUserRepository>().GetAsync(employee.UserId!.Value)).IsActive.ShouldBeFalse());
		var entries = (await ReadBookAsync(first, leave.EmployeeId)).Entries;
		entries.Single(x => x.Type == StaffServiceEventType.Exit).Superseded.ShouldBeTrue();
		entries.Single(x => x.Type == StaffServiceEventType.ExitReversed).EffectiveDate.ShouldBe(lastDay);

		(await ReadLatestCorrectionAsync(first, leave.EmployeeId)).SignInOff.ShouldBeTrue();
		using (var restored = await first.PostAsync($"/api/employees/{leave.EmployeeId}/exit-corrections/restore-sign-in", null))
			restored.IsSuccessStatusCode.ShouldBeTrue(await restored.Content.ReadAsStringAsync());
		(await ReadLatestCorrectionAsync(first, leave.EmployeeId)).SignInOff.ShouldBeFalse();
		await WithTenantAsync(async services =>
			(await services.GetRequiredService<IIdentityUserRepository>().GetAsync(employee.UserId!.Value)).IsActive.ShouldBeTrue());

		// The person can leave again, and the new exit is recorded as its own entry.
		await ExitAsync(first, leave.EmployeeId, lastDay.AddDays(1));
		(await ReadBookAsync(first, leave.EmployeeId)).Entries
			.Single(x => x.Type == StaffServiceEventType.Exit && !x.Superseded).EffectiveDate.ShouldBe(lastDay.AddDays(1));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Exit_cannot_be_corrected_or_undone_once_the_person_has_returned()
	{
		using var first = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		using var second = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(first);
		await ExitAsync(first, leave.EmployeeId, leave.End.AddDays(3));
		var request = await ReadCorrectionAsync(RequestExitCorrectionAsync(first, leave.EmployeeId, null));
		await WithTenantAsync(async services =>
		{
			var employees = services.GetRequiredService<IEmployeeRepository>();
			var former = await employees.GetAsync(leave.EmployeeId);
			typeof(Employee).GetProperty(nameof(Employee.HasSubsequentEmployment))!.SetValue(former, true);
			await employees.UpdateAsync(former, true);
		});

		await ExpectStatusAsync(DecideExitCorrectionAsync(second, leave.EmployeeId, request.Id, true),
			HttpStatusCode.Conflict, HRErrorCodes.ExitCorrectionAfterRehire);
		await ReadCorrectionAsync(DecideExitCorrectionAsync(second, leave.EmployeeId, request.Id, false));
		await ExpectStatusAsync(RequestExitCorrectionAsync(first, leave.EmployeeId, leave.End),
			HttpStatusCode.Conflict, HRErrorCodes.ExitCorrectionAfterRehire);
	}

	[Fact]
	public async Task Another_school_cannot_see_or_decide_an_exit_correction()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(admin);
		await ExitAsync(admin, leave.EmployeeId, leave.End.AddDays(3));
		var request = await ReadCorrectionAsync(RequestExitCorrectionAsync(admin, leave.EmployeeId, null));
		var otherSchool = Guid.NewGuid();
		using var outsider = CreateClientAs(Guid.NewGuid());
		outsider.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, otherSchool.ToString());

		using var list = await outsider.GetAsync($"/api/employees/{leave.EmployeeId}/exit-corrections");
		list.IsSuccessStatusCode.ShouldBeFalse();
		using var decision = await DecideExitCorrectionAsync(outsider, leave.EmployeeId, request.Id, true);
		decision.IsSuccessStatusCode.ShouldBeFalse();
		(await ReadEmployeeAsync(leave.EmployeeId)).EmployeeStatusType.ShouldBe(EmployeeStatusType.Left);
	}

	private async Task<EmployeeExitImpactDto> ReadExitImpactAsync(HttpClient client, Guid employeeId, DateOnly lastDay) =>
		(await client.GetFromJsonAsync<EmployeeExitImpactDto>(
			$"/api/employees/{employeeId}/exit-corrections/impact?lastDay={lastDay:yyyy-MM-dd}", JsonOptions))!;

	private static async Task ExitAsync(HttpClient client, Guid employeeId, DateOnly lastDay)
	{
		using var response = await client.PutAsJsonAsync($"/api/employees/{employeeId}/status",
			new EmployeeStatusUpdateRequest { EmployeeStatusType = 2, Remarks = "Contract ended", EffectiveDate = lastDay }, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
	}

	private static Task<HttpResponseMessage> RequestExitCorrectionAsync(HttpClient client, Guid employeeId, DateOnly? lastDay,
		string reason = "Wrong date entered") =>
		client.PostAsJsonAsync($"/api/employees/{employeeId}/exit-corrections", new RequestEmployeeExitCorrectionDto
		{
			Type = lastDay is null ? EmployeeExitCorrectionType.UndoExit : EmployeeExitCorrectionType.ChangeLastDay,
			LastDay = lastDay,
			Reason = reason
		}, JsonOptions);

	private static Task<HttpResponseMessage> DecideExitCorrectionAsync(HttpClient client, Guid employeeId, Guid id, bool approve) =>
		client.PostAsJsonAsync($"/api/employees/{employeeId}/exit-corrections/{id}/decision",
			new DecideEmployeeExitCorrectionDto { Approve = approve }, JsonOptions);

	private static async Task<EmployeeExitCorrectionDto> ReadCorrectionAsync(Task<HttpResponseMessage> request)
	{
		using var response = await request;
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<EmployeeExitCorrectionDto>(JsonOptions))!;
	}

	private static async Task<EmployeeExitCorrectionDto> ReadLatestCorrectionAsync(HttpClient client, Guid employeeId) =>
		(await client.GetFromJsonAsync<EmployeeExitCorrectionDto[]>($"/api/employees/{employeeId}/exit-corrections", JsonOptions))![0];

	private static async Task<StaffServiceBookDto> ReadBookAsync(HttpClient client, Guid employeeId) =>
		(await client.GetFromJsonAsync<StaffServiceBookDto>($"/api/employees/{employeeId}/service-book", JsonOptions))!;

	private async Task<Employee> ReadEmployeeAsync(Guid id)
	{
		Employee? employee = null;
		await WithTenantAsync(async services => employee = await services.GetRequiredService<IEmployeeRepository>().GetAsync(id));
		return employee!;
	}

	private Task SeedAttendanceDayAsync(Guid employeeId, DateOnly date) => WithTenantAsync(services =>
		services.GetRequiredService<IRepository<EmployeeAttendance, Guid>>().InsertAsync(new EmployeeAttendance
		{
			TenantId = Guid.Parse(TestAuthHandler.TestTenantId),
			EmployeeId = employeeId,
			EducationMediumStageId = Factory.SeededMediumStageId,
			AttendanceDate = date,
			StatusType = EmployeeAttendanceStatusType.Present
		}, true));
}
