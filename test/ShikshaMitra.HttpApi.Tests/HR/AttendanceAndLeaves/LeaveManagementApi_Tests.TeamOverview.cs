using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Dashboard;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveManagementApi_Tests
{
	private const string TeamOverviewUrl = $"{BaseUrl}/team-overview";
	private const string PrivateReason = "Private medical reason";

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Team_overview_counts_the_managers_team_and_leaves_out_their_own_requests()
	{
		var today = EmployeeTestHelper.SchoolToday;
		var policy = await CreateLeavePolicyFixtureAsync("TeamOverview");
		var (managerId, userId) = await AddStaffAsync("Manager", null);
		var (firstId, _) = await AddStaffAsync("First", managerId, "Science");
		var (secondId, _) = await AddStaffAsync("Second", managerId);
		var (outsideId, _) = await AddStaffAsync("Outside", null);
		// A returning person keeps an earlier record under the same manager chain.
		var (earlierId, _) = await AddStaffAsync("Earlier", managerId);
		await ChangeStaffAsync(managerId, manager =>
			typeof(Employee).GetProperty(nameof(Employee.PreviousEmploymentId))!.SetValue(manager, earlierId));

		var later = await AddLeaveAsync(firstId, 10, 11, LeavePaidType.Unpaid);
		var soon = await AddLeaveAsync(secondId, 2, 3);
		foreach (var hidden in new[] { managerId, earlierId, outsideId }) await AddLeaveAsync(hidden, 1, 1);
		var full = await AddLeaveAsync(firstId, 0, 1, approved: true);
		await AddLeaveAsync(secondId, 0, 0, approved: true, halfDay: true);
		var own = await AddLeaveAsync(managerId, 13, 20, approved: true);
		await AddLeaveAsync(secondId, 14, 15, approved: true);
		var lastOfWeek = await AddLeaveAsync(secondId, 6, 6, approved: true);
		var nextWeek = await AddLeaveAsync(secondId, 7, 7, approved: true);
		await AddLeaveAsync(firstId, -3, -1, approved: true);
		await AddLeaveAsync(outsideId, 0, 0, approved: true);

		using var client = CreateClientAs(userId);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		var (team, raw) = await ReadTeamOverviewAsync(client);
		team.AsOfDate.ShouldBe(today);
		(team.StaffCount, team.PendingCount, team.OldestPendingDays, team.PendingStartingSoon, team.AwayToday)
			.ShouldBe((4, 2, 0, 1, 2), raw);
		team.Pending.Select(x => x.LeaveId).ShouldBe([soon, later]);
		team.Pending[1].Department.ShouldBe("Science");
		team.Pending[1].Name.ShouldContain("First");
		(team.UpcomingCount, team.Upcoming.Count).ShouldBe((5, 5));
		team.Upcoming.Select(x => x.LeaveId).ShouldContain(full);
		team.Upcoming[^1].LeaveId.ShouldBe(own);
		team.Days.Select(x => x.Date).ShouldBe(Enumerable.Range(0, 14).Select(today.AddDays));
		(team.Days[0].Away, team.Days[0].HalfDay).ShouldBe((2, 1));
		(team.Days[1].Away, team.Days[1].HalfDay).ShouldBe((1, 0));
		team.Days.Where(x => x.Away > 0).Select(x => x.Date.DayNumber - today.DayNumber).ShouldBe([0, 1, 6, 7, 13]);
		team.Days[13].Away.ShouldBe(1);

		raw.ShouldNotContain(PrivateReason);
		raw.ShouldNotContain(outsideId.ToString());
		foreach (var name in new[] { "description", "reason", "remarks", "attachment" }) raw.ShouldNotContain(name, Case.Insensitive);
		using (var json = JsonDocument.Parse(raw))
		{
			var row = json.RootElement.GetProperty("pending")[0];
			row.GetProperty("from").GetString().ShouldBe(today.AddDays(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
			row.EnumerateObject().Select(x => x.Name).ShouldBe(["leaveId", "employeeId", "name", "department", "from", "to", "halfDay"]);
			json.RootElement.GetProperty("upcomingCount").GetInt32().ShouldBe(5);
		}

		var week = await ReadAsManagerAsync(windowDays: 7, upcomingLimit: 5);
		week.Upcoming[^1].LeaveId.ShouldBe(lastOfWeek);
		week.Upcoming.ShouldNotContain(x => x.LeaveId == nextWeek);
		(week.UpcomingCount, week.Days.Count).ShouldBe((3, 7));
		var shortened = await ReadAsManagerAsync(windowDays: 14, upcomingLimit: 2);
		(shortened.UpcomingCount, shortened.Upcoming.Count).ShouldBe((5, 2));

		// The approvals list shows the same requests plus the person's own.
		var yearId = await Factory.ReadCurrentAcademicYearIdAsync();
		await WithTenantAsync(async services =>
		{
			var policies = services.GetRequiredService<IRepository<LeavePolicy, Guid>>();
			var stored = await policies.GetAsync(policy.Id);
			typeof(LeavePolicy).GetProperty(nameof(LeavePolicy.AcademicYearId))!.SetValue(stored, yearId);
			await policies.UpdateAsync(stored);
		});
		var list = await client.GetFromJsonAsync<JsonElement>($"{BaseUrl}?academicYearId={yearId}&status=Pending&pageSize=100");
		list.GetProperty("items").GetArrayLength().ShouldBe(team.PendingCount + 2);

		async Task<LeaveTeamOverviewDto> ReadAsManagerAsync(int windowDays, int upcomingLimit)
		{
			LeaveTeamOverviewDto? result = null;
			await WithTenantAsync(async services =>
			{
				using var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
					[new(AbpClaimTypes.UserId, userId.ToString()), new(AbpClaimTypes.TenantId, TestAuthHandler.TestTenantId)], "Test")));
				result = await services.GetRequiredService<LeaveTeamOverviewReader>().ReadAsync(windowDays, upcomingLimit);
			});
			return result!;
		}

		async Task<(Guid Id, Guid UserId)> AddStaffAsync(string name, Guid? reportsTo, string? department = null)
		{
			var staff = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"Team{name}", department: department);
			await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, staff.Id);
			if (reportsTo is Guid id) await ChangeStaffAsync(staff.Id, x => x.AssignReportingManager(id));
			return (staff.Id, staff.UserId!.Value);
		}

		Task<Guid> AddLeaveAsync(Guid staffId, int from, int to, LeavePaidType paidType = LeavePaidType.Paid,
			bool approved = false, bool halfDay = false) => SeedTeamLeaveAsync(policy, staffId, today.AddDays(from), today.AddDays(to),
				paidType, approved, halfDay);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Team_overview_follows_the_leave_list_access_and_matches_the_hr_overview()
	{
		var today = EmployeeTestHelper.SchoolToday;
		var policy = await CreateLeavePolicyFixtureAsync("TeamAccess");
		var staff = await EmployeeTestHelper.CreateEmployeeAsync(Client, "TeamAccess");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, staff.Id);
		var pending = await SeedTeamLeaveAsync(policy, staff.Id, today.AddDays(-1), today, LeavePaidType.Paid, approved: false, halfDay: false);
		await SeedTeamLeaveAsync(policy, staff.Id, today, today.AddDays(3), LeavePaidType.Paid, approved: true, halfDay: false);

		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (team, _) = await ReadTeamOverviewAsync(admin);
		team.PendingCount.ShouldBeGreaterThanOrEqualTo(1);
		team.AwayToday.ShouldBe(team.Days[0].Away);
		team.Pending.Count.ShouldBeLessThanOrEqualTo(5);
		team.Upcoming.Count.ShouldBeLessThanOrEqualTo(8);

		var overview = (await admin.GetFromJsonAsync<HRDashboardOverviewDto>("/api/hr/dashboard/overview", JsonOptions))!;
		overview.LeaveState.ShouldBe(HRDashboardSectionState.Available);
		var leave = overview.Leave.ShouldNotBeNull();
		(leave.PendingRequests, leave.OldestPendingDays, leave.PendingStartingSoon, leave.AwayToday)
			.ShouldBe((team.PendingCount, team.OldestPendingDays, team.PendingStartingSoon, team.AwayToday));
		leave.Upcoming.Select(x => x.LeaveId).ShouldBe(
			team.Upcoming.Where(x => x.From < today.AddDays(7)).Take(5).Select(x => x.LeaveId));
		leave.UpcomingCount.ShouldBeInRange(leave.Upcoming.Count, team.UpcomingCount);

		using var self = CreateClientAs(staff.UserId!.Value);
		self.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		var (mine, mineRaw) = await ReadTeamOverviewAsync(self);
		(mine.StaffCount, mine.PendingCount, mine.OldestPendingDays, mine.AwayToday).ShouldBe((1, 0, null, 1));
		mineRaw.ShouldNotContain(pending.ToString());

		using var unlinked = CreateClientAs(Guid.NewGuid());
		(await unlinked.GetAsync(TeamOverviewUrl)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var anonymous = CreateAnonymousClient();
		(await anonymous.GetAsync(TeamOverviewUrl)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		using var otherSchool = await Factory.CreateOtherSchoolAdminAsync();
		var (other, _) = await ReadTeamOverviewAsync(otherSchool);
		(other.StaffCount, other.PendingCount, other.AwayToday, other.Pending.Count, other.Upcoming.Count).ShouldBe((0, 0, 0, 0, 0));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Reviewed_leave_still_waits_for_a_decision_in_both_overviews()
	{
		var today = EmployeeTestHelper.SchoolToday;
		var policy = await CreateLeavePolicyFixtureAsync("TeamReviewed");
		var staff = await EmployeeTestHelper.CreateEmployeeAsync(Client, "TeamReviewed");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, staff.Id);
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (before, _) = await ReadTeamOverviewAsync(admin);

		// The list shows only the earliest first days, and other tests leave requests waiting. Start before all of them.
		var first = before.Pending.Select(x => x.From).Append(today).Min().AddDays(-1);
		var reviewed = await SeedTeamLeaveAsync(policy, staff.Id, first, first,
			LeavePaidType.Paid, approved: false, halfDay: false);
		await ChangeLeaveAsync(reviewed, EmployeeLeaveStatusType.Reviewed);
		var waiting = await ReadBothAsync();
		waiting.PendingCount.ShouldBe(before.PendingCount + 1);
		waiting.Pending.ShouldContain(x => x.LeaveId == reviewed && x.EmployeeId == staff.Id);

		using var self = CreateClientAs(staff.UserId!.Value);
		self.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		(await ReadTeamOverviewAsync(self)).Team.PendingCount.ShouldBe(0);

		await ChangeLeaveAsync(reviewed, EmployeeLeaveStatusType.Rejected);
		var decided = await ReadBothAsync();
		decided.PendingCount.ShouldBe(before.PendingCount);
		decided.Pending.ShouldNotContain(x => x.LeaveId == reviewed);

		async Task<LeaveTeamOverviewDto> ReadBothAsync()
		{
			var (team, _) = await ReadTeamOverviewAsync(admin);
			var overview = (await admin.GetFromJsonAsync<HRDashboardOverviewDto>("/api/hr/dashboard/overview", JsonOptions))!;
			overview.Leave.ShouldNotBeNull().PendingRequests.ShouldBe(team.PendingCount);
			return team;
		}
	}

	private async Task<Guid> SeedTeamLeaveAsync(LeavePolicyResponse policy, Guid staffId, DateOnly from, DateOnly to,
		LeavePaidType paidType, bool approved, bool halfDay)
	{
		var id = await SeedPendingLeaveRequestAsync(staffId, policy.Id, policy.Rules.Single(x => x.PaidType == paidType.ToString()).Id,
			paidType, from.ToDateTime(TimeOnly.MinValue), PrivateReason, endDate: to.ToDateTime(TimeOnly.MinValue));
		if (approved || halfDay)
			await ChangeLeaveAsync(id, approved ? EmployeeLeaveStatusType.Approved : EmployeeLeaveStatusType.Pending, halfDay);
		return id;
	}

	private Task ChangeLeaveAsync(Guid id, EmployeeLeaveStatusType status, bool halfDay = false) => WithTenantAsync(async services =>
	{
		var leaves = services.GetRequiredService<IRepository<EmployeeLeave, Guid>>();
		var leave = await leaves.GetAsync(id);
		typeof(EmployeeLeave).GetProperty(nameof(EmployeeLeave.Status))!.SetValue(leave, status);
		if (halfDay) typeof(EmployeeLeave).GetProperty(nameof(EmployeeLeave.HalfDay))!.SetValue(leave, true);
		await leaves.UpdateAsync(leave);
	});

	private Task ChangeStaffAsync(Guid id, Action<Employee> change) => WithTenantAsync(async services =>
	{
		var employees = services.GetRequiredService<IEmployeeRepository>();
		var staff = await employees.GetAsync(id);
		change(staff);
		await employees.UpdateAsync(staff);
	});

	private static async Task<(LeaveTeamOverviewDto Team, string Raw)> ReadTeamOverviewAsync(HttpClient client)
	{
		using var response = await client.GetAsync(TeamOverviewUrl);
		var raw = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.OK, raw);
		response.Headers.CacheControl!.NoStore.ShouldBeTrue();
		return (JsonSerializer.Deserialize<LeaveTeamOverviewDto>(raw, JsonOptions)!, raw);
	}
}
