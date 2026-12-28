using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NSubstitute;
using NSubstitute.ClearExtensions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.HR.Payroll;

[Trait("Database", "PostgreSQL")]
[Collection(PayrollCalculationTestCollection.Name)]
public partial class PayrollPreviewPostgres_Tests(PayrollPostgresTestFactory factory, ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory), IClassFixture<PayrollPostgresTestFactory>
{
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);
	private const string Previews = "/api/payroll/run/previews";

	[PayrollPostgresFact]
	public async Task Register_keeps_finalized_staff_visible_without_a_preview_and_after_a_roster_change()
	{
		const string month = "2027-02";
		var route = $"/api/payroll/run/register?month={month}";
		factory.Barrier.Observe("HR_PayrollRunItems");
		var empty = await GetAndReadAsync<RunPayrollResponse>(route + "&page=2&pageSize=10");
		factory.Barrier.Observed.IsCompleted.ShouldBeFalse();
		empty.CurrentPage.ShouldBe(2);
		empty.PageSize.ShouldBe(10);
		empty.TotalPages.ShouldBe(0);
		empty.TotalCount.ShouldBe(0);
		empty.Readiness.Month.ShouldBe(month);
		empty.Readiness.EmployeeCount.ShouldBeGreaterThan(0);
		empty.IsGenerated.ShouldBeFalse();
		empty.PreviewRunId.ShouldBeNull();
		empty.PreviewLookup.ShouldBeNull();
		var withLookup = await GetAndReadAsync<RunPayrollResponse>(route + "&includePreview=true");
		withLookup.PreviewLookup.ShouldNotBeNull().CurrentRun.ShouldBeNull();
		empty.Items.ShouldBeEmpty();
		empty.Readiness.LockedCount.ShouldBe(0);
		(await GetAndReadAsync<RunPayrollResponse>(route + "&rowsOnly=true")).RegisterRows!.ShouldBeEmpty();
		using var anonymous = CreateAnonymousClient();
		using var unauthorized = Factory.CreateClient();
		// The synthetic permission checker grants every named policy unless constrained explicitly.
		anonymous.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "__none__");
		unauthorized.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "__none__");
		foreach (var endpoint in new[] { route, route + "&rowsOnly=true", route + "&includePreview=true", route + "&includePreview=true&compact=true" })
		{
			using var challenge = await anonymous.GetAsync(endpoint);
			challenge.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
			using var denied = await unauthorized.GetAsync(endpoint);
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			await denied.ShouldDenyWithoutDataAsync("registerRows");
		}

		var staffIds = new List<Guid>();
		var academicYearId = Guid.Empty;
		DateOnly? originalJoinDate = null;
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantId);
		await WithDatabaseAsync(async db =>
		{
			var start = new DateTime(2027, 2, 1);
			academicYearId = await db.Set<AcademicYear>().Where(x => x.StartDate <= start && x.EndDate >= start)
				.Select(x => x.Id).SingleAsync();
			staffIds = await db.Set<Employee>().Where(x => x.DateOfJoining < new DateOnly(2027, 2, 1)
				&& x.EmployeeStatusType == ShikshaMitra.Common.EmployeeStatusType.Active)
				.OrderBy(x => x.Id).Select(x => x.Id).Take(2).ToListAsync();
			staffIds.Count.ShouldBe(2);
			var employee = await db.Set<Employee>().SingleAsync(x => x.Id == staffIds[0]);
			originalJoinDate = employee.DateOfJoining;
			db.Entry(employee).Property(x => x.DateOfJoining).CurrentValue = new DateOnly(2027, 3, 1);
			var snapshot = new PayrollRunItemSnapshot(Guid.NewGuid(), TenantId, month, employee.Id)
			{ EmployeeName = "Register A", EmployeeIdentifier = "REGISTER-FINAL", GrossSalary = 12000m, NetPay = 12000m };
			snapshot.MarkLocked();
			db.Add(snapshot);
			var slip = await services.ServiceProvider.GetRequiredService<SalarySlipSnapshotWriter>()
				.GenerateOrGetSalarySlipFromSnapshotAsync(snapshot, [new("Basic", 12000m)], [], [], DayCalculationType.TotalMonthDays);
			slip.FinalizeSlip();
			await services.ServiceProvider.GetRequiredService<ISalarySlipRepository>().UpdateAsync(slip);
		});
		factory.Barrier.Observe("HR_PayrollRunItems");
		var issued = await GetAndReadAsync<RunPayrollResponse>(route);
		factory.Barrier.Observed.IsCompleted.ShouldBeTrue();
		issued.PreviewRunId.ShouldBeNull();
		issued.Items.Single().EmployeeId.ShouldBe(staffIds[0]);
		issued.Items.Single().NetPay.ShouldBe(12000);
		issued.Items.Single().IsLocked.ShouldBeTrue();
		issued.Readiness.LockedCount.ShouldBe(1);
		issued.Readiness.EmployeeCount.ShouldBe(empty.Readiness.EmployeeCount);

		route += $"&academicYearId={academicYearId}";
		using var create = await Client.PostAsJsonAsync(Previews, new { month, academicYearId });
		create.StatusCode.ShouldBe(HttpStatusCode.Accepted);
		var run = (await create.Content.ReadFromJsonAsync<PayrollPreviewStatusDto>(JsonOptions))!;
		run.AcademicYearId.ShouldBe(academicYearId);
		var queued = await GetAndReadAsync<RunPayrollResponse>(route + "&includePreview=true");
		queued.PreviewLookup!.CurrentRun!.Id.ShouldBe(run.Id);
		queued.PreviewLookup.CurrentRun.Status.ShouldBe("QUEUED");
		queued.IsCurrent.ShouldBeFalse();
		queued.Items.Single().IsLocked.ShouldBeTrue();
		await WithDatabaseAsync(async db =>
		{
			var stored = await db.PayrollPreviewRuns.SingleAsync(x => x.Id == run.Id);
			var revision = await db.Set<PayrollInputRevision>().Where(x => x.Id == TenantId)
				.Select(x => x.Revision).FirstOrDefaultAsync();
			var now = DateTime.UtcNow;
			stored.Start(revision, now);
			foreach (var (id, name, code) in new[]
			{
				(staffIds[0], "Register A", "REGISTER-FINAL"),
				(staffIds[1], "Register B", "REGISTER-WORKING")
			})
			{
				var issues = id == staffIds[1] ? new[] { "NO_WORKING_DAYS" } : Array.Empty<string>();
				db.Add(new PayrollPreviewEmployee(Guid.NewGuid(), TenantId, run.Id, id, name, code,
					JsonSerializer.Serialize(new RunPayrollItem { EmployeeId = id, EmployeeName = name, EmployeeIdentifier = code, NetPay = 500, IssueCodes = issues.ToList() }),
					22m, 500m, null, issues));
			}
			stored.Complete(JsonSerializer.Serialize(new RunPayrollReadinessSummary { Month = month }), now);
		});
		var first = await GetAndReadAsync<RunPayrollResponse>(route + "&pageSize=1");
		first.TotalCount.ShouldBe(2);
		first.Items.Single().NetPay.ShouldBe(12000);
		var beyondLast = await GetAndReadAsync<RunPayrollResponse>(route + "&pageSize=1&page=2");
		beyondLast.TotalCount.ShouldBe(2);
		beyondLast.Items.ShouldBeEmpty();
		beyondLast.Readiness.LockedCount.ShouldBe(1);
		var mixed = await GetAndReadAsync<RunPayrollResponse>(route + "&pageSize=10&includePreview=true");
		mixed.PreviewLookup.ShouldNotBeNull().CurrentRun.ShouldNotBeNull().Id.ShouldBe(run.Id);
		mixed.Items.Select(x => x.EmployeeId).ShouldBe(staffIds);
		var opening = await GetAndReadAsync<RunPayrollResponse>(route + "&rowsOnly=true");
		opening.PreviewRunId.ShouldBe(run.Id);
		opening.Items.ShouldBeEmpty();
		opening.IsCurrent.ShouldBeFalse();
		opening.Readiness.CanLock.ShouldBeFalse();
		opening.RegisterRows.ShouldNotBeNull();
		opening.RegisterRows.Select(x => x.EmployeeId).ShouldBe(staffIds);
		opening.RegisterRows.Select(x => x.EmployeeName).ShouldBe(["Register A", "Register B"]);
		opening.RegisterRows.Select(x => x.IsLocked).ShouldBe([true, false]);
		opening.RegisterRows[0].NetPay.ShouldBe(12000m);
		var firstOpeningPage = await GetAndReadAsync<RunPayrollResponse>(route + "&rowsOnly=true&sort=netPay&pageSize=1");
		firstOpeningPage.RegisterRows!.Single().EmployeeId.ShouldBe(staffIds[1]);
		var filteredOpening = await GetAndReadAsync<RunPayrollResponse>(route + "&rowsOnly=true&reviewState=LOCKED");
		filteredOpening.RegisterRows!.Single().EmployeeId.ShouldBe(staffIds[0]);
		var second = await GetAndReadAsync<RunPayrollResponse>(route + "&pageSize=1&page=1");
		second.Items.Single().EmployeeId.ShouldBe(staffIds[1]);
		var search = await GetAndReadAsync<RunPayrollResponse>(route + "&search=register-working");
		search.TotalCount.ShouldBe(1);
		var noMatches = await GetAndReadAsync<RunPayrollResponse>(route + "&search=unmatched-identifier");
		noMatches.TotalCount.ShouldBe(0);
		noMatches.Readiness.EmployeeCount.ShouldBe(issued.Readiness.EmployeeCount);
		search.Items.Single().IsLocked.ShouldBeFalse();
		search.Readiness.LockedCount.ShouldBe(1);
		search.Readiness.EmployeeCount.ShouldBe(issued.Readiness.EmployeeCount);
		var cheapest = await GetAndReadAsync<RunPayrollResponse>(route + "&sort=netPay&pageSize=1");
		cheapest.Items.Single().EmployeeId.ShouldBe(staffIds[1]);
		var critical = await GetAndReadAsync<RunPayrollResponse>(route + "&issueClass=CRITICAL&issueCode=NO_WORKING_DAYS");
		critical.Items.Single().EmployeeId.ShouldBe(staffIds[1]);
		var blocked = await GetAndReadAsync<RunPayrollResponse>(route + "&compact=true&includePreview=true&reviewState=BLOCKED");
		blocked.PreviewLookup!.CurrentRun!.Id.ShouldBe(run.Id);
		blocked.RegisterItems!.Single().EmployeeId.ShouldBe(staffIds[1]);
		blocked.Readiness.BlockedCount.ShouldBe(1);
		blocked.Readiness.LockedCount.ShouldBe(1);
		blocked.Readiness.EmployeeCount.ShouldBe(issued.Readiness.EmployeeCount);
		var locked = await GetAndReadAsync<RunPayrollResponse>(route + "&reviewState=LOCKED");
		locked.Items.Single().EmployeeId.ShouldBe(staffIds[0]);

		// Restoring the issued employee changes the eligible roster, so the previous preview no longer applies.
		await WithDatabaseAsync(async db =>
		{
			var employee = await db.Set<Employee>().SingleAsync(x => x.Id == staffIds[0]);
			db.Entry(employee).Property(x => x.DateOfJoining).CurrentValue = originalJoinDate;
		});
		var changed = await GetAndReadAsync<RunPayrollResponse>(route + "&compact=true&includePreview=true");
		changed.PreviewLookup!.CurrentRun.ShouldBeNull();
		changed.PreviewRunId.ShouldBeNull();
		changed.RegisterItems!.Single().EmployeeId.ShouldBe(staffIds[0]);
		changed.Readiness.BlockedCount.ShouldBe(0);
	}

	[PayrollPostgresFact]
	public async Task Month_lookup_opens_saved_payroll_without_creating_runs_or_jobs()
	{
		const string month = "2027-03";
		var lookup = $"{Previews}/current?month={month}";
		async Task<(int Runs, int Jobs)> CountsAsync()
		{
			var counts = (Runs: 0, Jobs: 0);
			await WithDatabaseAsync(async db =>
			{
				counts.Runs = await db.PayrollPreviewRuns.CountAsync();
				counts.Jobs = await db.Set<Volo.Abp.BackgroundJobs.BackgroundJobRecord>().CountAsync();
			});
			return counts;
		}

		var before = await CountsAsync();
		(await GetAndReadAsync<PayrollPreviewLookupDto>(lookup)).CurrentRun.ShouldBeNull();
		(await CountsAsync()).ShouldBe(before);

		var run = await StartAsync(month);
		var queued = await CountsAsync();
		var current = (await GetAndReadAsync<PayrollPreviewLookupDto>(lookup)).CurrentRun;
		current.ShouldNotBeNull();
		current.Id.ShouldBe(run.Id);
		current.Status.ShouldBe("QUEUED");
		(await CountsAsync()).ShouldBe(queued);

		// Persist a completed run directly. This contract test exercises lookup independently
		// of attendance, compensation and statutory setup for the selected fixture month.
		await WithDatabaseAsync(async db =>
		{
			var stored = await db.PayrollPreviewRuns.SingleAsync(x => x.Id == run.Id);
			var revision = await db.Set<PayrollInputRevision>().Where(x => x.Id == TenantId)
				.Select(x => x.Revision).FirstOrDefaultAsync();
			var now = DateTime.UtcNow;
			stored.Start(revision, now);
			stored.Complete(JsonSerializer.Serialize(new RunPayrollReadinessSummary()), now);
		});
		current = (await GetAndReadAsync<PayrollPreviewLookupDto>(lookup)).CurrentRun;
		current.ShouldNotBeNull();
		current.Id.ShouldBe(run.Id);
		current.IsCurrent.ShouldBeTrue();
		(await CountsAsync()).ShouldBe(queued);

		var replacement = await StartAsync(month, refresh: true);
		var saved = await CountsAsync();
		current = (await GetAndReadAsync<PayrollPreviewLookupDto>(lookup)).CurrentRun;
		current.ShouldNotBeNull();
		current.Id.ShouldBe(replacement.Id);
		current.LastCompletedRunId.ShouldBe(run.Id);
		(await CountsAsync()).ShouldBe(saved);
	}

	[PayrollPostgresFact]
	public async Task Performance_gates_for_50_and_1000_approved_compensation_employees()
	{
		var months = new List<(int Size, int Month)> { (50, 8), (1000, 9) };
		if (Environment.GetEnvironmentVariable("PAYROLL_LARGE_ROSTER") == "1")
			months.AddRange([(5000, 10), (10000, 11)]);
		foreach (var (size, monthNumber) in months)
		{
			var month = $"2026-{monthNumber:D2}";
			var before = await StartAsync(month);
			await ExpandSyntheticPopulationAsync(size - before.EmployeeCount, size, seedAttendance: false);
			await SeedAttendanceEvidenceAsync(size, new DateOnly(2026, monthNumber, 1));
			var run = await StartAsync(month);
			run.EmployeeCount.ShouldBe(size);
			var initialReads = factory.Barrier.ReadCounts;
			var watch = Stopwatch.StartNew();
			await ExecuteAsync(run.Id);
			var duration = watch.Elapsed;
			var reads = factory.Barrier.ReadCounts;
			output.WriteLine($"PERFORMANCE: {size} employees, worker SELECTs {reads.Selects - initialReads.Selects}, " +
				$"settings {reads.Settings - initialReads.Settings}, years {reads.Years - initialReads.Years}");
			var status = await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{run.Id}");
			status.Status.ShouldBe("SUCCEEDED", status.ErrorMessage);
			status.IsCurrent.ShouldBeTrue();
			output.WriteLine($"PERFORMANCE: {size} employees, worker {duration.TotalSeconds:F3}s");
			duration.ShouldBeLessThan(TimeSpan.FromSeconds(size == 50 ? 15 : 60 * (size / 1000)));
			(reads.Settings - initialReads.Settings).ShouldBe(1);
			(reads.Years - initialReads.Years).ShouldBe(2);
			await AssertAttendanceEvidenceAsync(month);
			var rows = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{run.Id}/employees?pageSize=50&search=PayrollPerf");
			rows.Items.ShouldNotBeEmpty();
			rows.Items.ShouldAllBe(item => item.GrossSalary > 0);
			await AssertCalculationInputsAreReadOnlyAsync(rows.Items.First().EmployeeId, monthNumber);
			var register = $"/api/payroll/run/register?month={month}";
			watch.Restart();
			var firstRows = await GetAndReadAsync<RunPayrollResponse>(register + "&rowsOnly=true");
			output.WriteLine($"PERFORMANCE: {size} employees, opening register {watch.Elapsed.TotalMilliseconds:F1}ms");
			firstRows.RegisterRows.ShouldNotBeNull();
			firstRows.RegisterRows.Count.ShouldBe(25);
			var fullPage = await GetAndReadAsync<RunPayrollResponse>(register);
			firstRows.RegisterRows.Select(x => x.EmployeeId).ShouldBe(fullPage.Items.Select(x => x.EmployeeId));
			await MeasureInteractiveAsync(month, run);
			if (size == 1000) await MeasureRecalculationAsync(month, run, rows.Items[0], rows.Items[1]);
		}
	}

	private async Task AssertCalculationInputsAreReadOnlyAsync(Guid employeeId, int month)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var start = new DateOnly(2026, month, 1);
		var attendance = await services.GetRequiredService<PayrollSnapshotRefreshLookupReader>()
			.GetAttendanceRecordsAsync([employeeId], start, start.AddMonths(1).AddDays(-1));
		attendance[employeeId].Count.ShouldBe(DateTime.DaysInMonth(2026, month));
		var compensation = await services.GetRequiredService<PayrollCompensationRevisionResolver>()
			.ResolveAsync([employeeId], 2026, month, Array.Empty<EmployeePayrollComponent>().ToLookup(x => x.EmployeeId));
		compensation[employeeId].Components.ShouldNotBeEmpty();
		db.ChangeTracker.Entries<EmployeeAttendance>().Count().ShouldBe(0);
		db.ChangeTracker.Entries<EmployeeCompensationRevision>().Count().ShouldBe(0);
		db.ChangeTracker.Entries<EmployeeCompensationRevisionLine>().Count().ShouldBe(0);
		await uow.CompleteAsync();
	}

	private Task ExpandSyntheticPopulationAsync(int count, int batch, Guid? targetTenant = null, Guid? roleId = null,
		Guid? policyId = null, bool seedAttendance = true) => WithDatabaseAsync(async db =>
	{
		count.ShouldBeGreaterThan(0);
		var school = targetTenant ?? TenantId;
		var identifiers = ProtectedStaffFixture.Identifiers(Factory.Services.GetRequiredService<ICurrentTenant>(), school, count, batch);
		var source = await db.Set<EmployeeCompensationRevision>()
			.Where(x => x.Status == CompensationRevisionStatus.Approved && !x.EmployeeId.Equals(Guid.Empty))
			.OrderBy(x => x.GrossSalary).FirstAsync();
		// LATERAL builds one clone per row. Expanding (jsonb_populate_record(...)).*
		// recalculates the composite once per column and times out on large fixtures.
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO "AppEmployees"
			SELECT clone.* FROM "AppEmployees" e CROSS JOIN jsonb_array_elements({identifiers}::jsonb) WITH ORDINALITY AS staff(fields, n)
			CROSS JOIN LATERAL jsonb_populate_record(NULL::"AppEmployees", to_jsonb(e) || staff.fields || jsonb_build_object(
			  'Id', gen_random_uuid(), 'TenantId', {school}, 'UserId', NULL, 'EmployeeCode', 'PERF-' || {batch} || '-' || n,
			  'RoleId', COALESCE({roleId}::uuid, e."RoleId"), 'ShiftId', CASE WHEN {school} = e."TenantId" THEN e."ShiftId" END,
			  'ReportingManagerUserId', NULL, 'FirstName', 'PayrollPerf', 'LastName', {batch} || '-' || n,
			  'Email', 'payroll-perf-' || {batch} || '-' || n || '@example.invalid',
			  'BankDetails_BankName', NULL, 'BankDetails_BranchName', NULL, 'BankDetails_AccountHolderName', NULL,
			  'BankDetails_AccountNumber', NULL, 'BankDetails_IfscCode', NULL,
			  'DateOfJoining', '2026-04-01', 'ConcurrencyStamp', gen_random_uuid()::text)) clone
			WHERE e."Id" = {source.EmployeeId};
			INSERT INTO "HR_EmployeeCompensationRevisions"
			SELECT clone.* FROM "HR_EmployeeCompensationRevisions" r CROSS JOIN "AppEmployees" e
			CROSS JOIN LATERAL jsonb_populate_record(NULL::"HR_EmployeeCompensationRevisions", to_jsonb(r) || jsonb_build_object(
			  'Id', gen_random_uuid(), 'TenantId', {school}, 'EmployeeId', e."Id",
			  'EsiPolicyId', COALESCE({policyId}::uuid, r."EsiPolicyId"), 'ConcurrencyStamp', gen_random_uuid()::text)) clone
			WHERE r."Id" = {source.Id} AND e."TenantId" = {school} AND e."EmployeeCode" LIKE 'PERF-' || {batch} || '-%';
			INSERT INTO "HR_EmployeeCompensationRevisionLines"
			SELECT clone.* FROM "HR_EmployeeCompensationRevisionLines" l CROSS JOIN "HR_EmployeeCompensationRevisions" r
			JOIN "AppEmployees" e ON e."Id" = r."EmployeeId"
			CROSS JOIN LATERAL jsonb_populate_record(NULL::"HR_EmployeeCompensationRevisionLines", to_jsonb(l) || jsonb_build_object(
			  'Id', gen_random_uuid(), 'TenantId', {school}, 'RevisionId', r."Id", 'EmployeeId', r."EmployeeId")) clone
			WHERE l."RevisionId" = {source.Id} AND e."TenantId" = {school} AND e."EmployeeCode" LIKE 'PERF-' || {batch} || '-%';
			""");
		if (!seedAttendance) return;
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO "AppEmployeeAttendances" ("Id", "TenantId", "EmployeeId", "AttendanceDate", "StatusType", "Source", "Remarks", "CreationTime", "IsDeleted")
			SELECT gen_random_uuid(), e."TenantId", e."Id", d::date, 'Present', 0, 'Synthetic performance fixture', NOW(), false
			FROM "AppEmployees" e CROSS JOIN generate_series('2026-08-01'::date, '2026-09-30'::date, '1 day') d
			WHERE e."TenantId" = {school} AND e."EmployeeCode" LIKE 'PERF-' || {batch} || '-%';
			""");
	});

	[PayrollPostgresFact]
	public async Task Expired_worker_cannot_renew_or_release_its_replacements_lease()
	{
		const string month = "2026-12";
		var firstOwns = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var replacementOwns = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var releaseReplacement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var first = WithLeaseAsync(month, async check =>
		{
			firstOwns.SetResult();
			await replacementOwns.Task.WaitAsync(TimeSpan.FromSeconds(30));
			(await Should.ThrowAsync<BusinessException>(check)).Code.ShouldBe("PAYROLL_PREVIEW_STALE");
			return true;
		});
		await firstOwns.Task.WaitAsync(TimeSpan.FromSeconds(30));
		await WithDatabaseAsync(async db =>
		{
			var lease = await db.Set<PayrollMonthLock>().SingleAsync(x => x.MonthYear == month);
			lease.Renew(DateTime.UtcNow.AddMinutes(-1));
			await db.SaveChangesAsync();
		});
		Guid replacementId = Guid.Empty;
		var replacement = WithLeaseAsync(month, async check =>
		{
			await check();
			await WithDatabaseAsync(async db =>
			{
				var lease = await db.Set<PayrollMonthLock>().SingleAsync(x => x.MonthYear == month);
				replacementId = lease.Id;
				lease.ExpiresAt.ShouldBeGreaterThan(DateTime.UtcNow.AddMinutes(10));
			});
			replacementOwns.SetResult();
			await releaseReplacement.Task.WaitAsync(TimeSpan.FromSeconds(30));
			return true;
		});
		try
		{
			await first;
			await WithDatabaseAsync(async db =>
				(await db.Set<PayrollMonthLock>().SingleAsync(x => x.MonthYear == month)).Id.ShouldBe(replacementId));
		}
		finally { releaseReplacement.TrySetResult(); }
		await replacement;
		await WithDatabaseAsync(async db =>
			(await db.Set<PayrollMonthLock>().AnyAsync(x => x.MonthYear == month)).ShouldBeFalse());
	}

	[PayrollPostgresFact]
	public async Task Database_failure_is_not_reported_as_month_contention()
	{
		factory.Barrier.FailNextLeaseRead();
		var watch = Stopwatch.StartNew();
		await Should.ThrowAsync<NpgsqlException>(() => WithLeaseAsync("2027-01", _ => Task.FromResult(true)));
		watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
	}

	[PayrollPostgresFact]
	public async Task Abandoned_attempt_recovers_and_retry_budget_is_bounded()
	{
		var measurements = new List<Dictionary<string, object?>>();
		var durations = new List<double>();
		using var listener = new MeterListener();
		listener.InstrumentPublished = (instrument, source) =>
		{
			if (instrument.Meter.Name == "ShikshaMitra.HR.Payroll" && instrument.Name == "payroll.preview.worker.duration")
				source.EnableMeasurementEvents(instrument);
		};
		listener.SetMeasurementEventCallback<double>((_, seconds, tags, _) =>
		{
			durations.Add(seconds);
			measurements.Add(tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value));
		});
		listener.Start();
		var recoverable = await StartAsync("2026-10");
		await WithDatabaseAsync(async db =>
		{
			var run = await db.PayrollPreviewRuns.SingleAsync(x => x.Id == recoverable.Id);
			run.Start(Guid.NewGuid(), DateTime.UtcNow.AddHours(-1));
			await db.SaveChangesAsync();
		});
		factory.PreviewLogger.ClearReceivedCalls();
		var before = factory.Barrier.UnscopedPayrollReads;
		await ExecuteAsync(recoverable.Id);
		factory.Barrier.UnscopedPayrollReads.ShouldBe(before);
		await ExecuteAsync(recoverable.Id);
		AssertCommittedOutcome("SUCCEEDED", "NONE", 2, LogLevel.Information);
		var recovered = await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{recoverable.Id}");
		recovered.Status.ShouldBe("SUCCEEDED", recovered.ErrorMessage);
		recovered.IsCurrent.ShouldBeTrue();

		var exhausted = await StartAsync("2026-11");
		await WithDatabaseAsync(async db =>
		{
			var run = await db.PayrollPreviewRuns.SingleAsync(x => x.Id == exhausted.Id);
			for (var attempt = 0; attempt < 3; attempt++) run.Start(Guid.NewGuid(), DateTime.UtcNow.AddHours(-1));
			await db.SaveChangesAsync();
		});
		await ExecuteAsync(exhausted.Id);
		await ExecuteAsync(exhausted.Id);
		AssertCommittedOutcome("FAILED", "PROCESSING", 3, LogLevel.Error);
		durations.ShouldAllBe(seconds => seconds >= 0);
		measurements.Select(m => (string)m["status"]!).ShouldBe(new[] { "SUCCEEDED", "FAILED" });
		foreach (var measurement in measurements)
			measurement.Keys.Order().ShouldBe(new[] { "category", "roster_band", "status" });
		var failed = await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{exhausted.Id}");
		failed.Status.ShouldBe("FAILED");
		failed.IsCurrent.ShouldBeFalse();
		await WithDatabaseAsync(async db =>
		{
			(await db.PayrollPreviewRuns.SingleAsync(x => x.Id == exhausted.Id)).Attempts.ShouldBe(3);
			(await db.PayrollPreviewEmployees.CountAsync(x => x.RunId == exhausted.Id)).ShouldBe(0);
		});
	}

	private void AssertCommittedOutcome(string status, string category, int attempt, LogLevel level, string? incidentTrace = null)
	{
		var logs = factory.PreviewLogger.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(ILogger.Log))
			.Select(call => call.GetArguments()).ToList();
		logs.Count.ShouldBe(incidentTrace == null ? 1 : 2);
		if (incidentTrace != null)
		{
			logs[0][0].ShouldBe(LogLevel.Error);
			logs[0][3].ShouldBeNull();
			var incident = ((IEnumerable<KeyValuePair<string, object?>>)logs[0][2]!)
				.ToDictionary(pair => pair.Key, pair => pair.Value);
			incident.Keys.Order().ShouldBe(new[] { "ExceptionType", "TraceId", "{OriginalFormat}" }.Order());
			incident["ExceptionType"].ShouldBe(nameof(NpgsqlException));
			incident["TraceId"].ShouldBe(incidentTrace);
		}
		var log = logs.Last();
		log[0].ShouldBe(level);
		log[3].ShouldBeNull();
		var fields = ((IEnumerable<KeyValuePair<string, object?>>)log[2]!)
			.ToDictionary(pair => pair.Key, pair => pair.Value);
		fields.Keys.Order().ShouldBe(new[] { "Attempt", "ElapsedMs", "PreviewCategory", "PreviewStatus", "RosterBand", "{OriginalFormat}" }.Order());
		fields["PreviewStatus"].ShouldBe(status);
		fields["PreviewCategory"].ShouldBe(category);
		fields["Attempt"].ShouldBe(attempt);
		fields["RosterBand"].ShouldBeOneOf("0-50", "51-250", "251-1000", "1001+");
		((double)fields["ElapsedMs"]!).ShouldBeGreaterThanOrEqualTo(0);
		factory.PreviewLogger.ClearReceivedCalls();
	}

	private async Task<T> WithLeaseAsync<T>(string month, Func<Func<Task>, Task<T>> action)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantId);
		return await scope.ServiceProvider.GetRequiredService<PayrollSnapshotLockProvider>().WithMonthLockAsync(month, action);
	}

	[PayrollPostgresFact]
	public async Task New_school_bootstraps_esic_before_preview_calculation_and_reuses_it_on_retry()
	{
		const string month = "2027-01";
		List<EsiPayrollConfiguration> seeded = [];
		await WithDatabaseAsync(async db =>
		{
			var configurations = db.Set<EsiPayrollConfiguration>().Where(x => x.TenantId == TenantId);
			seeded = await configurations.AsNoTracking().ToListAsync();
			await configurations.ExecuteDeleteAsync();
		});

		try
		{
			var stale = await StartAsync(month, refresh: true);
			stale.EmployeeCount.ShouldBeGreaterThan(0);
			await WithDatabaseAsync(async db =>
			{
				var stored = await db.PayrollPreviewRuns.SingleAsync(x => x.Id == stale.Id);
				db.Entry(stored).Property(x => x.ScopeFingerprint).CurrentValue = new string('0', 64);
			});
			factory.PreviewLogger.ClearReceivedCalls();
			await ExecuteAsync(stale.Id);
			AssertCommittedOutcome("SUPERSEDED", "STALE", 0, LogLevel.Information);
			await WithDatabaseAsync(async db =>
			{
				(await db.PayrollPreviewRuns.SingleAsync(x => x.Id == stale.Id)).Status.ShouldBe("SUPERSEDED");
				(await db.Set<EsiPayrollConfiguration>().AnyAsync()).ShouldBeFalse();
			});

			await ChangeAttendanceAsync(new DateOnly(2027, 1, 4));
			var run = await StartAsync(month);
			factory.Barrier.FailNextCommand("AppEmployeeAttendances");
			using (var trace = new Activity("test-preview").SetIdFormat(ActivityIdFormat.W3C).Start())
			{
				var providerFailures = 0;
				factory.PreviewLogger.WhenForAnyArgs(sink => sink.LogInformation("Synthetic provider"))
					.Do(_ =>
					{
						providerFailures++;
						throw new InvalidOperationException("Synthetic provider failure");
					});
				try
				{
					await ExecuteAsync(run.Id).WaitAsync(TimeSpan.FromSeconds(30));
					providerFailures.ShouldBe(2);
					AssertCommittedOutcome("QUEUED", "PROCESSING", 1, LogLevel.Warning, trace.TraceId.ToString());
				}
				finally
				{
					factory.PreviewLogger.ClearSubstitute();
				}
			}
			(await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{run.Id}")).Status.ShouldBe("QUEUED");
			Guid baselineId = default;
			var revision = await ReadMonthRevisionAsync(month);
			await WithDatabaseAsync(async db =>
			{
				var baseline = await db.Set<EsiPayrollConfiguration>().SingleAsync();
				baseline.RequestFingerprint.ShouldBe(EsiPayrollConfigurationResolver.BaselineKey);
				baselineId = baseline.Id;
				(await db.PayrollPreviewRuns.SingleAsync(x => x.Id == run.Id)).InputRevision.ShouldBe(revision);
			});

			await ExecuteAsync(run.Id).WaitAsync(TimeSpan.FromSeconds(30));
			AssertCommittedOutcome("SUCCEEDED", "NONE", 2, LogLevel.Information);
			var finished = await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{run.Id}");
			finished.Status.ShouldBe("SUCCEEDED", finished.ErrorMessage);
			finished.IsCurrent.ShouldBeTrue();
			finished.CompletedEmployees.ShouldBe(run.EmployeeCount);
			await WithDatabaseAsync(async db =>
			{
				var staffId = await db.Set<Employee>().Where(x => x.UserId == Guid.Parse(TestAuthHandler.TestUserId))
					.Select(x => x.Id).SingleAsync();
				var snapshot = await db.Set<PayrollRunItemSnapshot>().SingleAsync(x => x.EmployeeId == staffId && x.MonthYear == month);
				var preview = await db.PayrollPreviewEmployees.SingleAsync(x => x.RunId == run.Id && x.EmployeeId == staffId);
				var item = JsonSerializer.Deserialize<RunPayrollItem>(preview.ItemJson)!;
				snapshot.ProrationFactor.ShouldBeInRange(0.0001m, 0.9999m);
				item.ProrationFactor.ShouldBe(snapshot.ProrationFactor);
				item.HolidayImpactJson.ShouldBe(snapshot.HolidayImpactJson);
			});

			var refresh = await StartAsync(month, refresh: true);
			await ExecuteAsync(refresh.Id).WaitAsync(TimeSpan.FromSeconds(30));
			(await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{refresh.Id}")).IsCurrent.ShouldBeTrue();
			await WithDatabaseAsync(async db =>
			{
				(await db.Set<EsiPayrollConfiguration>().SingleAsync()).Id.ShouldBe(baselineId);
				(await ReadMonthRevisionAsync(month)).ShouldBe(revision);
			});
		}
		finally
		{
			await WithDatabaseAsync(async db =>
			{
				await db.Set<EsiPayrollConfiguration>().Where(x => x.TenantId == TenantId).ExecuteDeleteAsync();
				db.AddRange(seeded);
			});
		}
	}

	[PayrollPostgresFact]
	public async Task Concurrent_starts_share_one_job_and_paged_results_keep_full_summary()
	{
		var requests = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => StartAsync("2026-07")));
		requests.Select(x => x.Id).Distinct().Count().ShouldBe(1);
		var run = requests[0];
		await WithDatabaseAsync(async db =>
		{
			(await db.PayrollPreviewRuns.CountAsync(x => x.Id == run.Id)).ShouldBe(1);
			var jobs = await db.Database.SqlQueryRaw<int>(
				"""SELECT COUNT(*)::int AS "Value" FROM "AbpBackgroundJobs" WHERE "JobArgs" LIKE {0}""",
				$"%{run.Id}%").SingleAsync();
			jobs.ShouldBe(1);
		});
		var watch = Stopwatch.StartNew();
		await ExecuteAsync(run.Id);
		output.WriteLine($"Cold calculation: {run.EmployeeCount} employees in {watch.Elapsed.TotalSeconds:F2}s.");
		var status = await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{run.Id}");
		status.Status.ShouldBe("SUCCEEDED", status.ErrorMessage);
		status.IsCurrent.ShouldBeTrue();
		var first = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{run.Id}/employees?page=0&pageSize=10");
		var empty = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{run.Id}/employees?page=0&pageSize=10&search=__no_matches__");
		first.Items.Count.ShouldBeLessThanOrEqualTo(10);
		empty.TotalCount.ShouldBe(0);
		empty.Readiness!.EmployeeCount.ShouldBe(first.Readiness!.EmployeeCount);
		first.Readiness.EmployeeCount.ShouldBe(run.EmployeeCount);
		(await StartAsync("2026-07")).Id.ShouldBe(run.Id);
		using var otherTenant = await Factory.CreateOtherSchoolAdminAsync();
		using var foreign = await otherTenant.GetAsync($"{Previews}/{run.Id}");
		await foreign.ShouldDenyWithoutDataAsync("employeeCount");
	}

	[PayrollPostgresFact]
	public async Task Attendance_changed_during_calculation_cannot_publish_or_lock_stale_results()
	{
		var run = await StartAsync("2026-06", refresh: true);
		factory.Barrier.Arm();
		var calculation = ExecuteAsync(run.Id);
		try
		{
			await factory.Barrier.Reached.WaitAsync(TimeSpan.FromSeconds(30));
			await ChangeAttendanceAsync(new DateOnly(2026, 6, 2));
		}
		finally { factory.Barrier.Release(); }
		await calculation;
		await WithDatabaseAsync(async db =>
		{
			var stored = await db.PayrollPreviewRuns.SingleAsync(x => x.Id == run.Id);
			stored.Status.ShouldBe("QUEUED");
			stored.Attempts.ShouldBe(1);
			(await db.PayrollPreviewEmployees.CountAsync(x => x.RunId == run.Id)).ShouldBe(0);
		});
		await ExecuteAsync(run.Id);
		var status = await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{run.Id}");
		status.Status.ShouldBe("SUCCEEDED", status.ErrorMessage);
		status.IsCurrent.ShouldBeTrue();
		var page = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{run.Id}/employees?pageSize=10");
		var selected = page.Items.First().EmployeeId;
		await ChangeAttendanceAsync(new DateOnly(2026, 6, 2));
		var body = new { month = run.Month, run.AcademicYearId, previewRunId = run.Id, employeeIds = new[] { selected } };
		foreach (var endpoint in new[] { "/api/payroll/run/reviews", "/api/payroll/run" })
		{
			var rejected = await Client.PostAsJsonAsync(endpoint, body);
			rejected.StatusCode.ShouldBe(HttpStatusCode.Conflict, await rejected.Content.ReadAsStringAsync());
			(await rejected.Content.ReadAsStringAsync()).ShouldContain("PAYROLL_PREVIEW_STALE");
		}
		(await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{run.Id}")).IsCurrent.ShouldBeFalse();
	}

	[PayrollPostgresFact]
	public async Task Review_activity_is_durable_and_new_completed_preview_rejects_old_commands()
	{
		const string month = "2026-05";
		await UseIndependentReviewerAsync();
		await CompleteMonthAsync(new DateOnly(2026, 5, 1));
		const string reviews = "/api/payroll/run/reviews";
		const string activity = $"/api/hr/audit-events?entityType=payroll_run&payrollMonth={month}";
		var original = await StartAsync(month);
		await ExecuteAsync(original.Id);
		var page = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{original.Id}/employees?pageSize=10");
		var staff = page.Items.First();
		var command = new PayrollRunReviewRequest
		{
			Month = month, PreviewRunId = original.Id, AcademicYearId = original.AcademicYearId,
			EmployeeIds = [staff.EmployeeId], OperationId = Guid.NewGuid()
		};

		factory.Barrier.FailNextCommand("INSERT INTO \"HR_AuditEvents\"");
		(await Client.PostAsJsonAsync(reviews, command)).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
		factory.Barrier.InjectedCommandFailed.ShouldBeTrue();
		(await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{original.Id}/employees"))
			.Items.Single(x => x.EmployeeId == staff.EmployeeId).ReviewStatus.ShouldBe(ReviewStatuses.Pending);
		(await GetAndReadAsync<PagedResultDto<HrAuditEventDto>>(activity)).TotalCount.ShouldBe(0);

		(await Client.PostAsJsonAsync(reviews, command)).EnsureSuccessStatusCode();
		(await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{original.Id}/employees"))
			.Items.Single(x => x.EmployeeId == staff.EmployeeId).ReviewStatus.ShouldBe(ReviewStatuses.Reviewed);
		using var remove = new HttpRequestMessage(HttpMethod.Delete, reviews)
		{
			Content = JsonContent.Create(new PayrollRunReviewRequest
			{
				Month = month, PreviewRunId = original.Id, AcademicYearId = original.AcademicYearId,
				EmployeeIds = [staff.EmployeeId], OperationId = Guid.NewGuid()
			})
		};
		(await Client.SendAsync(remove)).EnsureSuccessStatusCode();
		(await Client.PostAsJsonAsync(reviews, command)).EnsureSuccessStatusCode();
		(await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{original.Id}/employees"))
			.Items.Single(x => x.EmployeeId == staff.EmployeeId).ReviewStatus.ShouldBe(ReviewStatuses.Pending);

		var replacement = await StartAsync(month, refresh: true);
		replacement.Id.ShouldNotBe(original.Id);
		(await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{original.Id}")).IsCurrent.ShouldBeTrue();
		await ExecuteAsync(replacement.Id);
		(await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{replacement.Id}")).IsCurrent.ShouldBeTrue();
		(await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{original.Id}")).IsCurrent.ShouldBeFalse();
		(await Client.PostAsJsonAsync(reviews, command)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await Client.PostAsJsonAsync("/api/payroll/run", command)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

		var history = await GetAndReadAsync<PagedResultDto<HrAuditEventDto>>(activity);
		history.TotalCount.ShouldBe(2);
		history.Items.Select(x => x.Action).ShouldBe(["review_removed", "reviewed"]);
		history.Items.ShouldAllBe(x => x.EntityId == original.Id && x.ActorUserId.HasValue);
		history.Items.ShouldAllBe(x => x.ContextJson != null && !x.ContextJson.Contains(staff.EmployeeId.ToString()));
		(await GetAndReadAsync<PagedResultDto<HrAuditEventDto>>($"{activity}&academicYearId={Guid.NewGuid()}"))
			.TotalCount.ShouldBe(0);
		(await GetAndReadAsync<PagedResultDto<HrAuditEventDto>>(activity.Replace(month, "2026-04")))
			.Items.ShouldAllBe(x => x.EntityName == "2026-04");
		using var unauthenticated = Factory.CreateClient();
		unauthenticated.DefaultRequestHeaders.Add("X-Skip-Auth", "true");
		(await unauthenticated.GetAsync(activity)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		(await unauthenticated.GetAsync($"/api/hr/payroll_run/{original.Id}/audit-events"))
			.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	[PayrollPostgresFact]
	public async Task Payroll_activity_includes_legacy_locks_in_the_selected_year_and_month()
	{
		var academicYearId = Guid.NewGuid();
		var occurredAt = DateTime.UtcNow;
		HrAuditEvent CreateEvent(string name, string action, int month, Guid? yearId = null, string entityType = "payroll_run") => new(
			Guid.NewGuid(), TenantId, yearId ?? academicYearId, entityType, Guid.NewGuid(), name, action,
			Guid.Parse(TestAuthHandler.TestUserId), "Synthetic payroll reviewer", occurredAt, "Synthetic audit fixture",
			contextJson: JsonSerializer.Serialize(new { requestedMonth = name, year = 2026, monthNumber = month, employeeCount = 1 }));

		var expected = new[]
		{
			CreateEvent("2026-10-01", "locked", 10),
			CreateEvent("OCTOBER-2026", "locked", 10),
			CreateEvent("2026-10", "locked", 10),
			CreateEvent("2026-10", "reviewed", 10)
		};
		await WithDatabaseAsync(async db =>
		{
			db.HrAuditEvents.AddRange(expected);
			db.HrAuditEvents.AddRange(
				CreateEvent("JANUARY-2026", "locked", 1),
				CreateEvent("NOVEMBER-2026", "locked", 11),
				CreateEvent("2026-10-01", "locked", 10, Guid.NewGuid()),
				CreateEvent("2026-10", "review_unchanged", 10),
				CreateEvent("2026-10", "locked", 10, entityType: "payroll_policy"));
			await db.SaveChangesAsync();
		});

		const string audit = "/api/hr/audit-events?entityType=payroll_run";
		var history = await GetAndReadAsync<PagedResultDto<HrAuditEventDto>>($"{audit}&academicYearId={academicYearId}&payrollMonth=2026-10");
		history.TotalCount.ShouldBe(expected.Length);
		history.Items.Select(x => x.Id).Order().ShouldBe(expected.Select(x => x.Id).Order());
		var january = await GetAndReadAsync<PagedResultDto<HrAuditEventDto>>($"{audit}&academicYearId={academicYearId}&payrollMonth=2026-01");
		january.TotalCount.ShouldBe(1);
		january.Items.Single().EntityName.ShouldBe("JANUARY-2026");
	}

	private async Task<PayrollPreviewStatusDto> StartAsync(string month, bool refresh = false)
	{
		var watch = Stopwatch.StartNew();
		var response = await Client.PostAsJsonAsync(Previews, new { month, refresh });
		response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
		output.WriteLine($"Start {month}: {watch.Elapsed.TotalMilliseconds:F0}ms");
		return (await response.Content.ReadFromJsonAsync<PayrollPreviewStatusDto>(JsonOptions))!;
	}

	private async Task ExecuteAsync(Guid runId, Guid? school = null)
	{
		using var scope = Factory.Services.CreateScope();
		await scope.ServiceProvider.GetRequiredService<PayrollPreviewBackgroundJob>().ExecuteAsync(
			new PayrollPreviewJobArgs { TenantId = school ?? TenantId, RunId = runId });
	}

	private async Task<Guid> ReadMonthRevisionAsync(string month)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		return await scope.ServiceProvider.GetRequiredService<IPayrollInputRevisionStore>().ReadMonthAsync(month);
	}

	private Task CompleteMonthAsync(DateOnly first) => WithDatabaseAsync(async db =>
	{
		var last = first.AddMonths(1).AddDays(-1);
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO "AppEmployeeAttendances" ("Id", "TenantId", "EmployeeId", "AttendanceDate", "StatusType", "Source", "Remarks", "CreationTime", "IsDeleted")
			SELECT gen_random_uuid(), e."TenantId", e."Id", d::date, 'Present', 0, 'Complete payroll month', NOW(), false
			FROM "AppEmployees" e CROSS JOIN generate_series({first}::timestamp, {last}::timestamp, '1 day') d
			WHERE e."TenantId" = {TenantId} AND e."EmployeeCode" NOT LIKE 'PERF-%'
			AND NOT EXISTS (SELECT 1 FROM "AppEmployeeAttendances" a WHERE a."EmployeeId" = e."Id" AND a."AttendanceDate" = d::date);
			""");
	});

	private Task ChangeAttendanceAsync(DateOnly date) => RecordAttendanceAsync(date, toggle: true);

	private async Task<Guid> RecordAttendanceAsync(DateOnly date, bool toggle = false)
	{
		var employeeId = Guid.Empty;
		await WithDatabaseAsync(async db =>
		{
			employeeId = await db.Set<Employee>().Where(x => x.UserId == Guid.Parse(TestAuthHandler.TestUserId))
				.Select(x => x.Id).SingleAsync();
			var attendance = await db.Set<EmployeeAttendance>().SingleOrDefaultAsync(x => x.EmployeeId == employeeId && x.AttendanceDate == date);
			if (attendance == null)
				db.Set<EmployeeAttendance>().Add(new EmployeeAttendance
				{
					TenantId = TenantId, EmployeeId = employeeId, AttendanceDate = date,
					StatusType = EmployeeAttendanceStatusType.Present, Remarks = "Synthetic payroll fixture",
				});
			else
				attendance.StatusType = toggle && attendance.StatusType == EmployeeAttendanceStatusType.Present
					? EmployeeAttendanceStatusType.FullDayLeave : EmployeeAttendanceStatusType.Present;
			await db.SaveChangesAsync();
		});
		return employeeId;
	}

	private async Task WithDatabaseAsync(Func<ShikshaMitraDbContext, Task> action, Guid? school = null)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school ?? TenantId);
		using var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		await action(db);
		await uow.CompleteAsync();
	}
}
