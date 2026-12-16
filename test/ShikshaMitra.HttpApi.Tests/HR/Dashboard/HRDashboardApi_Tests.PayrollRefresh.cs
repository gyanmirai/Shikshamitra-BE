using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Settings;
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
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Incomplete_Payroll_Refresh_Should_Preserve_Last_Confirmed_Payload(bool hasConfirmedPayload)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		await ClearDashboardPreviewsAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var previewId = Guid.NewGuid();
		var confirmedAt = new DateTime(2025, 1, 1, 6, 0, 0, DateTimeKind.Utc);
		const string confirmedPayload = """{"payroll":{"employeeCount":17}}""";

		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var currentTenant = services.GetRequiredService<ICurrentTenant>();
		var uowManager = services.GetRequiredService<IUnitOfWorkManager>();
		var repository = services.GetRequiredService<IRepository<HrDashboardPreview, Guid>>();
		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var preview = new HrDashboardPreview(previewId, tenantId, HrDashboardKeys.Payroll, HrDashboardScopeKeys.HrWide);
			if (hasConfirmedPayload)
			{
				preview.MarkReady(confirmedPayload, 1, confirmedAt);
			}
			preview.MarkRefreshing(null, confirmedAt.AddDays(1));
			await repository.InsertAsync(preview, autoSave: true);
			await uow.CompleteAsync();
		}

		var job = services.GetRequiredService<HrDashboardPreviewRefreshBackgroundJob>();
		await job.ExecuteAsync(new HrDashboardPreviewRefreshJobArgs
		{
			TenantId = tenantId,
			PreviewId = previewId,
			DashboardKey = HrDashboardKeys.Payroll,
			ScopeKey = HrDashboardScopeKeys.HrWide
		});

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var preview = await repository.GetAsync(previewId);
			preview.Status.ShouldBe(HrDashboardPreviewStatus.Failed);
			preview.LastError.ShouldNotBeNull().ShouldContain("current payroll preview");
			preview.PayloadJson.ShouldBe(hasConfirmedPayload ? confirmedPayload : "{}");
			preview.LastRefreshedAt.ShouldBe(hasConfirmedPayload ? confirmedAt : null);
			await uow.CompleteAsync();
		}
		for (var poll = 0; poll < 2; poll++)
		{
			var failed = await Client.GetFromJsonAsync<HRDashboardPreviewDto>($"{BaseUrl}/previews/Payroll");
			failed!.Status.ShouldBe(HrDashboardPreviewStatus.Failed);
			failed.IsStale.ShouldBeTrue();
			failed.LastError.ShouldNotBeNull().ShouldContain("current payroll preview");
			failed.LastSuccessfulRefreshAt.ShouldBe(hasConfirmedPayload ? confirmedAt : null);
		}

		using var response = await Client.PostAsync($"{BaseUrl}/previews/Payroll/refresh", content: null);
		response.EnsureSuccessStatusCode();
		var retry = await response.Content.ReadFromJsonAsync<HRDashboardPreviewDto>();
		retry!.Status.ShouldBe(HrDashboardPreviewStatus.Refreshing);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public void Failure_Cooldown_Should_Expire_Independently_Of_Last_Success()
	{
		var preview = new HrDashboardPreview(Guid.NewGuid(), Guid.NewGuid(), HrDashboardKeys.Payroll, HrDashboardScopeKeys.HrWide);
		var failedAt = DateTime.UtcNow;
		preview.MarkReady("{}", 1, failedAt.AddDays(-1));
		preview.MarkFailed("Unavailable", failedAt);
		HRDashboardPreviewService.IsCoolingDown(preview, failedAt.AddMinutes(4)).ShouldBeTrue();
		HRDashboardPreviewService.IsCoolingDown(preview, failedAt.AddMinutes(5)).ShouldBeFalse();
		preview.MarkReady("{}", 1, failedAt.AddMinutes(1));
		HRDashboardPreviewService.IsCoolingDown(preview, failedAt.AddMinutes(2)).ShouldBeFalse();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Payroll_Job_Should_Recover_From_Stale_And_Incomplete_Runs_Using_Saved_Scoped_Data()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		await ClearDashboardPreviewsAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var actor = Guid.Parse(TestAuthHandler.TestUserId);
		var today = EmployeeTestHelper.SchoolToday;
		var month = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
		var issuedId = await AddEmployeeAsync("Issued");
		var reviewedId = await AddEmployeeAsync("Reviewed");
		var pendingId = await AddEmployeeAsync("Pending");

		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var slips = services.GetRequiredService<ISalarySlipRepository>();
		var runs = services.GetRequiredService<IRepository<PayrollPreviewRun, Guid>>();
		var employees = services.GetRequiredService<IRepository<PayrollPreviewEmployee, Guid>>();
		var reviews = services.GetRequiredService<IRepository<PayrollRunReview, Guid>>();
		var snapshots = services.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>();
		var queries = services.GetRequiredService<IAsyncQueryableExecuter>();
		var job = services.GetRequiredService<HrDashboardPreviewRefreshBackgroundJob>();
		var preview = new HrDashboardPreview(Guid.NewGuid(), tenantId, HrDashboardKeys.Payroll, HrDashboardScopeKeys.HrWide);
		Guid slipId;
		long snapshotCount;
		using (var unit = units.Begin(requiresNew: true))
		{
			await services.GetRequiredService<IRepository<HrDashboardPreview, Guid>>().InsertAsync(preview);
			slipId = await FinalizeDashboardSlipAsync(services, tenantId, month, issuedId);
			snapshotCount = await snapshots.GetCountAsync();
			await unit.CompleteAsync();
		}

		var expectedTotal = 0;
		var expectedLocked = 0;
		Guid currentRunId = Guid.Empty;
		foreach (var source in new[] { "wrong-scope", "stale", "incomplete", "current" })
		{
			using (var unit = units.Begin(requiresNew: true))
			{
				var staff = await services.GetRequiredService<IEmployeeRepository>().GetQueryableAsync();
				var ids = await PayrollScopedEmployeeResolver.ReadEligibleIdsAsync(staff, today.Year, today.Month, queries);
				var issued = await queries.ToListAsync((await services.GetRequiredService<PayrollMonthCoverageReader>()
					.GetIssuedAsync(month, staff)).Select(x => x.EmployeeId).Distinct());
				expectedTotal = ids.Union(issued).Count();
				expectedLocked = issued.Count;
				var fingerprint = PayrollPreviewRunAppService.ScopeFingerprint(source == "wrong-scope" ? [reviewedId] : ids);
				var run = new PayrollPreviewRun(Guid.NewGuid(), tenantId, actor, month, null, fingerprint, ids.Count, DateTime.UtcNow);
				run.Start(source == "stale" ? Guid.NewGuid() : await services.GetRequiredService<IPayrollInputRevisionStore>().ReadAsync(), DateTime.UtcNow);
				run.Complete("{}", DateTime.UtcNow);
				await runs.InsertAsync(run, autoSave: true);
				await employees.InsertManyAsync(ids.Where(id => source != "incomplete" || id != pendingId)
					.Select(id => new PayrollPreviewEmployee(Guid.NewGuid(), tenantId, run.Id, id, "Synthetic", "TEST", "{}",
						issueCodes: id == pendingId || id == issuedId ? [IssueCodes.NoAttendance] : [])));
				if (source == "current")
				{
					currentRunId = run.Id;
					await reviews.InsertAsync(new PayrollRunReview(Guid.NewGuid(), tenantId, month, reviewedId, actor, DateTime.UtcNow, run.Id));
				}
				await unit.CompleteAsync();
			}

			using var response = await Client.PostAsync($"{BaseUrl}/previews/Payroll/refresh", null);
			response.EnsureSuccessStatusCode();
			await job.ExecuteAsync(new HrDashboardPreviewRefreshJobArgs
			{
				PreviewId = preview.Id, TenantId = tenantId, DashboardKey = HrDashboardKeys.Payroll,
				ScopeKey = HrDashboardScopeKeys.HrWide, RequestedByUserId = actor
			});
			var result = await Client.GetFromJsonAsync<HRDashboardPreviewDto>($"{BaseUrl}/previews/Payroll");
			if (source != "current")
			{
				result!.Status.ShouldBe(HrDashboardPreviewStatus.Failed, source);
				result.LastSuccessfulRefreshAt.ShouldBeNull();
				continue;
			}

			result!.Status.ShouldBe(HrDashboardPreviewStatus.Ready, result.LastError);
			result.LastError.ShouldBeNull();
			result.IsStale.ShouldBeFalse();
			var data = JsonSerializer.Deserialize<HRDashboardPayrollPreviewDto>(result.PayloadJson, JsonSerializerOptions.Web)!;
			data.Month.ShouldBe(month);
			data.EmployeeCount.ShouldBe(expectedTotal);
			data.LockedCount.ShouldBe(expectedLocked);
			data.ReviewedCount.ShouldBe(1);
			data.PendingCount.ShouldBe(expectedTotal - expectedLocked - 1);
			data.MissingAttendanceCount.ShouldBe(1);
			data.BlockingIssues.ShouldContain(IssueCodes.NoAttendance);
			data.CanLock.ShouldBeFalse();
		}

		using (var unit = units.Begin(requiresNew: true))
		{
			(await snapshots.GetCountAsync()).ShouldBe(snapshotCount);
			(await slips.GetAsync(slipId)).Status.ShouldBe(SalarySlipStatus.Finalized);
			(await reviews.GetAsync(x => x.PreviewRunId == currentRunId)).ReviewedByUserId.ShouldBe(actor);
			var run = await runs.GetAsync(currentRunId);
			run.Status.ShouldBe("SUCCEEDED");
			run.Supersede(DateTime.UtcNow);
			await runs.UpdateAsync(run);
			await unit.CompleteAsync();
		}

		async Task<Guid> AddEmployeeAsync(string suffix)
		{
			var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"Dashboard{suffix}",
				dateOfJoining: DateTime.UtcNow.AddDays(-7));
			await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
			return employee.Id;
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Fully_Issued_Stage_Should_Use_Only_Its_Own_Slips_Without_A_Working_Run()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		await ClearDashboardPreviewsAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.NewGuid();
		var month = EmployeeTestHelper.SchoolToday.ToString("yyyy-MM", CultureInfo.InvariantCulture);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		Guid stageId;
		using (var unit = units.Begin(requiresNew: true))
		{
			var stage = await services.GetRequiredService<EducationMediumStageManager>()
				.CreateAsync(EmployeeTestHelper.DefaultMediumId, $"Payroll scope {Guid.NewGuid():N}");
			await services.GetRequiredService<IEducationMediumStageRepository>().InsertAsync(stage);
			stageId = stage.Id;
			await unit.CompleteAsync();
		}

		var allowed = await EmployeeTestHelper.CreateEmployeeAsync(Client, "ScopedPayroll", dateOfJoining: new DateTime(2025, 12, 1));
		var outside = await EmployeeTestHelper.CreateEmployeeAsync(Client, "OutsidePayroll", dateOfJoining: new DateTime(2025, 12, 1));
		await AssignStaffOrganizationAsync(allowed.Id, stageId);
		await AssignStaffOrganizationAsync(outside.Id, EmployeeTestHelper.DefaultMediumStageId);
		await EnsureUserHasStageScopeAsync(userId, stageId);
		using var client = CreateClientAs(userId);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "HR.PayrollManagement.Dashboard.View");
		using var denied = await client.GetAsync($"{BaseUrl}/previews/Payroll");
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		client.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			"HR.Dashboard.View,HR.PayrollManagement.Dashboard.View");
		var queued = await client.GetFromJsonAsync<HRDashboardPreviewDto>($"{BaseUrl}/previews/Payroll");
		queued!.ScopeKey.ShouldNotBe(HrDashboardScopeKeys.HrWide);
		Guid previewId;
		using (var unit = units.Begin(requiresNew: true))
		{
			await FinalizeDashboardSlipAsync(services, tenantId, month, allowed.Id);
			await FinalizeDashboardSlipAsync(services, tenantId, month, outside.Id);
			previewId = (await services.GetRequiredService<IRepository<HrDashboardPreview, Guid>>()
				.GetAsync(x => x.DashboardKey == HrDashboardKeys.Payroll && x.ScopeKey == queued.ScopeKey)).Id;
			await unit.CompleteAsync();
		}

		await services.GetRequiredService<HrDashboardPreviewRefreshBackgroundJob>().ExecuteAsync(new HrDashboardPreviewRefreshJobArgs
		{
			TenantId = tenantId, PreviewId = previewId, ScopeKey = queued.ScopeKey,
			DashboardKey = HrDashboardKeys.Payroll, RequestedByUserId = userId
		});
		var result = await client.GetFromJsonAsync<HRDashboardPreviewDto>($"{BaseUrl}/previews/Payroll");
		result!.Status.ShouldBe(HrDashboardPreviewStatus.Ready, result.LastError);
		var data = JsonSerializer.Deserialize<HRDashboardPayrollPreviewDto>(result.PayloadJson, JsonSerializerOptions.Web)!;
		data.EmployeeCount.ShouldBe(1);
		data.LockedCount.ShouldBe(1);
		data.PendingCount.ShouldBe(0);
		data.CanLock.ShouldBeFalse();
	}

	private static async Task<Guid> FinalizeDashboardSlipAsync(IServiceProvider services, Guid tenantId, string month, Guid employeeId)
	{
		var slip = await services.GetRequiredService<SalarySlipSnapshotWriter>().GenerateOrGetSalarySlipFromSnapshotAsync(
			new PayrollRunItemSnapshot(Guid.NewGuid(), tenantId, month, employeeId) { NetPay = 15000m },
			[new("Basic", 15000m)], [], [], DayCalculationType.TotalMonthDays);
		slip.FinalizeSlip();
		await services.GetRequiredService<ISalarySlipRepository>().UpdateAsync(slip);
		return slip.Id;
	}
}
