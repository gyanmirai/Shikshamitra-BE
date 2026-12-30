using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Dashboard;

public partial class HRDashboardApi_Tests
{
	private const string PayrollOverviewUrl = "/api/payroll/run/overview";
	private const string RunPayrollView = "HR.PayrollManagement.RunPayroll.View";
	private const string PayslipView = "HR.PayrollManagement.GenerateSalarySlip.View";
	private const string PayrollDashboardView = "HR.PayrollManagement.Dashboard.View";
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Payroll_Overview_Should_Match_The_Register_And_Separate_Amounts_By_Permission()
	{
		var school = await SeedPayrollMonthAsync();
		using var operatorClient = CreatePayrollClient(school.UserId, RunPayrollView);
		var (overview, raw) = await ReadPayrollOverviewAsync(operatorClient, school.Month);

		var cycle = overview.Cycle.ShouldNotBeNull();
		overview.Month.ShouldBe(school.Month);
		(cycle.StaffCount, cycle.NotCalculated, cycle.ToReview, cycle.Reviewed, cycle.Submitted, cycle.Issued, cycle.Paid)
			.ShouldBe((7, 1, 1, 2, 1, 1, 1), raw);
		(cycle.NotCalculated + cycle.ToReview + cycle.Reviewed + cycle.Submitted + cycle.Issued + cycle.Paid + cycle.UnderReview)
			.ShouldBe(cycle.StaffCount);
		// The issued member of staff also has a blocking code in the run, but nothing is left to fix for them.
		(cycle.BlockedCount, cycle.MissingAttendanceCount, cycle.MissingSalaryStructureCount, cycle.PolicyConfigurationIssueCount)
			.ShouldBe((2, 2, 1, 0));
		cycle.BlockingIssues.ShouldBe([new(IssueCodes.NoAttendance, 2), new(IssueCodes.MissingSalaryStructure, 1)]);
		cycle.RunState.ShouldBe(PayrollCycleRunState.Current);
		cycle.LastCalculatedAt.ShouldNotBeNull();
		overview.Amounts.ShouldBe(new PayrollOverviewAmountsDto(21_000m, 30_000m, 15_000m));
		overview.Trend!.Select(x => x.Month).ShouldBe(Enumerable.Range(-5, 6).Select(offset => ShiftMonth(school.Month, offset)));
		overview.Trend!.Select(x => (x.StaffCount, x.NetPay)).ShouldBe([(0, 0m), (0, 0m), (0, 0m), (1, 15_000m), (0, 0m), (2, 30_000m)]);
		using (var json = JsonDocument.Parse(raw))
		{
			json.RootElement.GetProperty("cycle").GetProperty("runState").GetString().ShouldBe("Current");
			json.RootElement.GetProperty("cycle").GetProperty("blockingIssues")[0].GetProperty("code").GetString().ShouldBe(IssueCodes.NoAttendance);
		}

		await ShouldMatchRegisterAsync(operatorClient, school.Month, cycle);

		using var viewer = CreatePayrollClient(school.UserId, PayrollDashboardView);
		var (counts, countsRaw) = await ReadPayrollOverviewAsync(viewer, school.Month);
		JsonSerializer.Serialize(counts.Cycle).ShouldBe(JsonSerializer.Serialize(cycle));
		counts.Capabilities.ShouldBe(new(true, false, false));
		counts.Amounts.ShouldBeNull();
		counts.Trend.ShouldBeNull();
		countsRaw.ShouldNotContain("netPay", Case.Insensitive);

		using var payslips = CreatePayrollClient(school.UserId, PayslipView);
		var (issued, _) = await ReadPayrollOverviewAsync(payslips, school.Month);
		issued.Capabilities.ShouldBe(new(false, false, true));
		issued.Cycle.ShouldBeNull();
		issued.Amounts.ShouldBe(new PayrollOverviewAmountsDto(null, 30_000m, 15_000m));
		issued.Trend.ShouldBe(overview.Trend);

		using var hr = CreatePayrollClient(school.UserId, $"HR.Dashboard.View,HR.LeaveManagement.LeaveCenter.View,{PayrollDashboardView}");
		var hrRaw = await hr.GetStringAsync($"{BaseUrl}/overview");
		var hrOverview = JsonSerializer.Deserialize<HRDashboardOverviewDto>(hrRaw, JsonOptions)!;
		hrOverview.PayrollState.ShouldBe(HRDashboardSectionState.Available);
		JsonSerializer.Serialize(hrOverview.Payroll).ShouldBe(
			JsonSerializer.Serialize(new HRDashboardPayrollCycleDto(school.Month, cycle)));
		hrRaw.ShouldNotContain("netPay", Case.Insensitive);
		// This scoped user has no staff record, so there is no leave to show and nothing failed.
		(hrOverview.LeaveState, hrOverview.Leave).ShouldBe((HRDashboardSectionState.Unavailable, null));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Payroll_Overview_Should_Report_The_Latest_Calculation_State()
	{
		var school = await SeedPayrollMonthAsync();
		using var client = CreatePayrollClient(school.UserId, RunPayrollView);
		var yearId = await Factory.ReadCurrentAcademicYearIdAsync();
		var (otherYear, _) = await ReadPayrollOverviewAsync(client, school.Month, yearId);
		otherYear.Cycle!.RunState.ShouldBe(PayrollCycleRunState.NotStarted);
		(otherYear.Cycle.NotCalculated, otherYear.Cycle.Issued, otherYear.Cycle.Paid).ShouldBe((5, 1, 1));
		otherYear.Cycle.LastCalculatedAt.ShouldBeNull();
		otherYear.Amounts!.WorkingNetPay.ShouldBeNull();
		await ShouldMatchRegisterAsync(client, school.Month, otherYear.Cycle, yearId);

		var runId = Guid.Empty;
		await InPayrollUnitAsync(async services => runId = await AddRunAsync(services, school.Month, school.EmployeeIds));
		(await ReadPayrollOverviewAsync(client, school.Month)).Overview.Cycle!.RunState.ShouldBe(PayrollCycleRunState.Calculating);
		await ChangeRunAsync(runId, run => run.Fail("TEST_FAILURE", DateTime.UtcNow));
		var failed = (await ReadPayrollOverviewAsync(client, school.Month)).Overview.Cycle!;
		failed.RunState.ShouldBe(PayrollCycleRunState.Failed);
		(failed.ToReview, failed.Reviewed, failed.Submitted).ShouldBe((1, 2, 1));

		await InPayrollUnitAsync(async services =>
		{
			var id = await AddRunAsync(services, school.Month, school.EmployeeIds);
			var runs = services.GetRequiredService<IRepository<PayrollPreviewRun, Guid>>();
			var run = await runs.GetAsync(id);
			run.Start(Guid.NewGuid(), DateTime.UtcNow);
			run.Complete("{}", DateTime.UtcNow);
			await runs.UpdateAsync(run);
		});
		var stale = (await ReadPayrollOverviewAsync(client, school.Month)).Overview.Cycle!;
		stale.RunState.ShouldBe(PayrollCycleRunState.OutOfDate);
		stale.NotCalculated.ShouldBe(5);
		await ShouldMatchRegisterAsync(client, school.Month, stale);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Payroll_Overview_Should_Deny_Unrelated_Grants_And_Stay_Within_The_School()
	{
		var school = await SeedPayrollMonthAsync();
		using var denied = CreatePayrollClient(school.UserId, "HR.Dashboard.View,HR.PayrollManagement.Overview.View");
		(await denied.GetAsync($"{PayrollOverviewUrl}?month={school.Month}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var anonymous = CreateAnonymousClient();
		(await anonymous.GetAsync($"{PayrollOverviewUrl}?month={school.Month}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		using var unscoped = CreatePayrollClient(Guid.NewGuid(), RunPayrollView);
		(await unscoped.GetAsync($"{PayrollOverviewUrl}?month={school.Month}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var client = CreatePayrollClient(school.UserId, RunPayrollView);
		(await client.GetAsync($"{PayrollOverviewUrl}?month=soon")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await client.GetAsync(PayrollOverviewUrl)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		using var otherSchool = await Factory.CreateOtherSchoolAdminAsync();
		var (other, _) = await ReadPayrollOverviewAsync(otherSchool, school.Month);
		other.Cycle!.StaffCount.ShouldBe(0);
		other.Cycle.RunState.ShouldBe(PayrollCycleRunState.NotStarted);
		other.Amounts.ShouldBe(new PayrollOverviewAmountsDto(null, 0m, 0m));
		other.Trend!.Count.ShouldBe(6);
		other.Trend.ShouldAllBe(x => x.StaffCount == 0 && x.NetPay == 0m);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Hr_Overview_Should_Count_The_Same_Payroll_Staff_With_And_Without_Staff_Access()
	{
		var school = await SeedPayrollMonthAsync();
		(await ShouldMatchPayrollAsync()).ShouldBe((7, PayrollCycleRunState.Current));
		var first = DateOnly.ParseExact($"{school.Month}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
		var lastMonth = first.AddDays(-1);
		await InPayrollUnitAsync(async services =>
		{
			var staff = await services.GetRequiredService<IRepository<Employee, Guid>>().GetQueryableAsync();
			// Left before the month, joins after it, and left without a leaving date.
			await LeaveAsync(school.EmployeeIds[0], lastMonth, null);
			await staff.Where(x => x.Id == school.EmployeeIds[1]).ExecuteUpdateAsync(row => row
				.SetProperty(x => x.DateOfJoining, first.AddMonths(1)));
			await LeaveAsync(school.EmployeeIds[4], null, null);
			// Left before the month with final pay in it, and left on its first day.
			await LeaveAsync(school.EmployeeIds[2], lastMonth, first);
			await LeaveAsync(school.EmployeeIds[3], first, null);

			Task LeaveAsync(Guid id, DateOnly? left, DateOnly? finalPay) => staff.Where(x => x.Id == id)
				.ExecuteUpdateAsync(row => row
					.SetProperty(x => x.EmployeeStatusType, EmployeeStatusType.Left)
					.SetProperty(x => x.StatusEffectiveDate, left)
					.SetProperty(x => x.StatusLastChangedAt, new DateTimeOffset(lastMonth.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero))
					.SetProperty(x => x.FinalPayMonth, finalPay));
		});

		// The calculation covered other staff, so none of it applies any more.
		(await ShouldMatchPayrollAsync()).ShouldBe((4, PayrollCycleRunState.NotStarted));

		async Task<(int, PayrollCycleRunState)> ShouldMatchPayrollAsync()
		{
			using var payroll = CreatePayrollClient(school.UserId, PayrollDashboardView);
			var expected = (await ReadPayrollOverviewAsync(payroll, school.Month)).Overview.Cycle!;
			foreach (var staffAccess in new[] { "", ",HR.Employee.EmployeeList.View" })
			{
				using var hr = CreatePayrollClient(school.UserId, $"HR.Dashboard.View,{PayrollDashboardView}{staffAccess}");
				var overview = (await hr.GetFromJsonAsync<HRDashboardOverviewDto>($"{BaseUrl}/overview", JsonOptions))!;
				(overview.Workforce != null).ShouldBe(staffAccess != "");
				JsonSerializer.Serialize(overview.Payroll).ShouldBe(
					JsonSerializer.Serialize(new HRDashboardPayrollCycleDto(school.Month, expected)));
			}
			return (expected.StaffCount, expected.RunState);
		}
	}

	private sealed record PayrollMonthSeed(Guid UserId, string Month, Guid[] EmployeeIds);

	/// <summary>Seven staff in their own section, one at each step of the month plus one reviewed by a section reviewer.</summary>
	private async Task<PayrollMonthSeed> SeedPayrollMonthAsync()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var month = EmployeeTestHelper.SchoolToday.ToString("yyyy-MM", CultureInfo.InvariantCulture);
		var stageId = Guid.Empty;
		await InPayrollUnitAsync(async services =>
		{
			var stage = await services.GetRequiredService<EducationMediumStageManager>()
				.CreateAsync(EmployeeTestHelper.DefaultMediumId, $"Payroll overview {Guid.NewGuid():N}");
			await services.GetRequiredService<IEducationMediumStageRepository>().InsertAsync(stage);
			stageId = stage.Id;
		});
		var staff = new Guid[7];
		for (var i = 0; i < staff.Length; i++)
		{
			staff[i] = (await EmployeeTestHelper.CreateEmployeeAsync(Client, $"PayOverview{i}", dateOfJoining: new DateTime(2025, 12, 1))).Id;
			await AssignStaffOrganizationAsync(staff[i], stageId);
		}
		var userId = Guid.NewGuid();
		await EnsureUserHasStageScopeAsync(userId, stageId);
		var paidSlipId = Guid.Empty;
		await InPayrollUnitAsync(async services =>
		{
			await FinalizeDashboardSlipAsync(services, TenantId, month, staff[5]);
			await FinalizeDashboardSlipAsync(services, TenantId, ShiftMonth(month, -2), staff[5]);
			paidSlipId = await FinalizeDashboardSlipAsync(services, TenantId, month, staff[6]);
		});
		await InPayrollUnitAsync(async services =>
		{
			var slips = services.GetRequiredService<ISalarySlipRepository>();
			var paid = await slips.GetAsync(paidSlipId);
			paid.RecordPayment(DateTimeOffset.UtcNow, "TEST-PAYMENT", userId, Guid.NewGuid());
			await slips.UpdateAsync(paid);
		});
		await InPayrollUnitAsync(async services =>
		{
			var runs = services.GetRequiredService<IRepository<PayrollPreviewRun, Guid>>();
			var run = await runs.GetAsync(await AddRunAsync(services, month, staff));
			run.Start(await services.GetRequiredService<IPayrollInputRevisionStore>().ReadMonthAsync(month), DateTime.UtcNow);
			run.Complete("{}", DateTime.UtcNow);
			await runs.UpdateAsync(run);
			// staff[0] has no calculated row.
			string[][] issues =
				[[], [IssueCodes.NoAttendance, IssueCodes.MissingSalaryStructure], [], [IssueCodes.NoAttendance], [], [IssueCodes.NoAttendance], []];
			await services.GetRequiredService<IRepository<PayrollPreviewEmployee, Guid>>().InsertManyAsync(
				Enumerable.Range(1, 6).Select(i => new PayrollPreviewEmployee(Guid.NewGuid(), TenantId, run.Id, staff[i],
					$"Synthetic {i}", $"TEST{i}", "{}", netPay: i * 1_000m, issueCodes: issues[i])));
			await services.GetRequiredService<IRepository<PayrollRunReview, Guid>>().InsertManyAsync(
				new[] { staff[2], staff[3], staff[4] }.Select(id =>
					new PayrollRunReview(Guid.NewGuid(), TenantId, month, id, userId, DateTime.UtcNow, run.Id)));
			await ClaimAsync(staff[3], section: true);
			await ClaimAsync(staff[4], section: false);

			async Task ClaimAsync(Guid employeeId, bool section)
			{
				var submission = new PayrollSubmission(Guid.NewGuid(), TenantId, null, month, run.Id, run.InputRevision, userId,
					section ? Guid.Empty : Guid.NewGuid(), false, 1, null, 0m, 1, DateTime.UtcNow,
					section ? stageId : null, section ? EmployeeTestHelper.DefaultRoleId : null);
				await services.GetRequiredService<IRepository<PayrollSubmission, Guid>>().InsertAsync(submission);
				var claim = new PayrollEmployeeClaim(Guid.NewGuid(), TenantId, month, employeeId);
				claim.Claim(submission.Id);
				await services.GetRequiredService<IRepository<PayrollEmployeeClaim, Guid>>().InsertAsync(claim);
			}
		});
		return new(userId, month, staff);
	}

	private static async Task<Guid> AddRunAsync(IServiceProvider services, string month, Guid[] staff)
	{
		var run = new PayrollPreviewRun(Guid.NewGuid(), TenantId, Guid.Parse(TestAuthHandler.TestUserId), month, null,
			PayrollPreviewRunAppService.ScopeFingerprint(staff), staff.Length, DateTime.UtcNow);
		await services.GetRequiredService<IRepository<PayrollPreviewRun, Guid>>().InsertAsync(run, autoSave: true);
		return run.Id;
	}

	private Task ChangeRunAsync(Guid id, Action<PayrollPreviewRun> change) => InPayrollUnitAsync(async services =>
	{
		var runs = services.GetRequiredService<IRepository<PayrollPreviewRun, Guid>>();
		var run = await runs.GetAsync(id);
		change(run);
		await runs.UpdateAsync(run);
	});

	private async Task InPayrollUnitAsync(Func<IServiceProvider, Task> action)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		await action(scope.ServiceProvider);
		await unit.CompleteAsync();
	}

	private HttpClient CreatePayrollClient(Guid userId, string permissions)
	{
		var client = CreateClientAs(userId);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, permissions);
		return client;
	}

	private static async Task<(PayrollOverviewDto Overview, string Raw)> ReadPayrollOverviewAsync(
		HttpClient client, string month, Guid? academicYearId = null)
	{
		using var response = await client.GetAsync($"{PayrollOverviewUrl}?month={month}&academicYearId={academicYearId}");
		var raw = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.OK, raw);
		response.Headers.CacheControl!.NoStore.ShouldBeTrue();
		return (JsonSerializer.Deserialize<PayrollOverviewDto>(raw, JsonOptions)!, raw);
	}

	private static async Task ShouldMatchRegisterAsync(HttpClient client, string month, PayrollCycleDto cycle, Guid? academicYearId = null)
	{
		var all = await ReadAsync("");
		all.Readiness.EmployeeCount.ShouldBe(cycle.StaffCount);
		all.Readiness.LockedCount.ShouldBe(cycle.Issued + cycle.Paid + cycle.UnderReview);
		all.IsCurrent.ShouldBe(cycle.RunState == PayrollCycleRunState.Current);
		(await ReadAsync("&reviewState=PENDING")).TotalCount.ShouldBe(cycle.ToReview);
		(await ReadAsync("&reviewState=REVIEWED")).TotalCount.ShouldBe(cycle.Reviewed);
		(await ReadAsync("&reviewState=SUBMITTED")).TotalCount.ShouldBe(cycle.Submitted);
		(await ReadAsync("&issueClass=CRITICAL")).TotalCount.ShouldBe(cycle.BlockedCount);

		async Task<RunPayrollResponse> ReadAsync(string filter) => (await client.GetFromJsonAsync<RunPayrollResponse>(
			$"/api/payroll/run/register?month={month}&academicYearId={academicYearId}&pageSize=100{filter}", JsonOptions))!;
	}

	private static string ShiftMonth(string month, int offset) =>
		DateOnly.ParseExact($"{month}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture)
			.AddMonths(offset).ToString("yyyy-MM", CultureInfo.InvariantCulture);
}
