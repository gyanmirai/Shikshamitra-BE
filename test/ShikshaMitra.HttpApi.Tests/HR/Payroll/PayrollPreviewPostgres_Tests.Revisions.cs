using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

public partial class PayrollPreviewPostgres_Tests
{
	[PayrollPostgresFact]
	public async Task Ineffective_esi_policy_blocks_only_the_affected_staff_member()
	{
		const string month = "2026-09";
		using var client = Factory.CreateClient();
		var school = await SeedSchoolAsync(client, 2, 4231);
		var blocked = school.Employees[0];
		await WithDatabaseAsync(async db =>
		{
			var policy = new Statutory.EsiPolicy(Guid.NewGuid(), school.Tenant, "No effective rule", "NO_RULE", false);
			db.Add(policy);
			await db.SaveChangesAsync();
			await db.Set<Compensation.EmployeeCompensationRevision>().Where(x => x.EmployeeId == blocked)
				.ExecuteUpdateAsync(set => set.SetProperty(x => x.EsiPolicyId, policy.Id));
		}, school.Tenant);
		using var start = await client.PostAsJsonAsync(Previews, new { month });
		start.StatusCode.ShouldBe(HttpStatusCode.Accepted);
		var run = (await start.Content.ReadFromJsonAsync<PayrollPreviewStatusDto>(JsonOptions))!;
		await ExecuteAsync(run.Id, school.Tenant);
		var rows = await client.GetFromJsonAsync<RunPayrollResponse>($"{Previews}/{run.Id}/employees", JsonOptions);
		rows!.Items.Single(x => x.EmployeeId == blocked).IssueCodes.ShouldContain("ESI_POLICY_REQUIRED");
		rows.Items.Single(x => x.EmployeeId != blocked).IssueCodes.ShouldNotContain("ESI_POLICY_REQUIRED");
		foreach (var id in school.Employees)
		{
			using var response = await client.PostAsJsonAsync("/api/payroll/run/reviews", new PayrollRunReviewRequest
			{
				Month = month, PreviewRunId = run.Id, AcademicYearId = run.AcademicYearId,
				EmployeeIds = [id], OperationId = Guid.NewGuid()
			});
			if (id == blocked) ((int)response.StatusCode).ShouldBeInRange(400, 499);
			else response.StatusCode.ShouldBe(HttpStatusCode.OK);
		}
	}

	[PayrollPostgresFact]
	public async Task Two_batches_review_one_thousand_staff_and_one_correction_preserves_the_other_999()
	{
		const string month = "2026-09";
		using var client = Factory.CreateClient();
		var school = await SeedSchoolAsync(client, 1000, 4200);

		async Task<PayrollPreviewStatusDto> CalculateAsync()
		{
			using var start = await client.PostAsJsonAsync(Previews, new { month });
			start.StatusCode.ShouldBe(HttpStatusCode.Accepted);
			var run = (await start.Content.ReadFromJsonAsync<PayrollPreviewStatusDto>(JsonOptions))!;
			run.EmployeeCount.ShouldBe(1000);
			await ExecuteAsync(run.Id, school.Tenant);
			return run;
		}

		var original = await CalculateAsync();
		var ids = new List<Guid>();
		for (var page = 0; page < 10; page++)
		{
			var rows = await client.GetFromJsonAsync<RunPayrollResponse>(
				$"{Previews}/{original.Id}/employees?pageSize=100&page={page}", JsonOptions);
			ids.AddRange(rows!.Items.Select(x => x.EmployeeId));
		}
		ids.Order().ShouldBe(school.Employees.Order());
		foreach (var group in ids.Chunk(500))
		{
			var timer = Stopwatch.StartNew();
			using var result = await client.PostAsJsonAsync("/api/payroll/run/reviews", new PayrollRunReviewRequest
			{
				Month = month, PreviewRunId = original.Id, AcademicYearId = original.AcademicYearId,
				EmployeeIds = group.ToList(), OperationId = Guid.NewGuid()
			});
			result.StatusCode.ShouldBe(HttpStatusCode.OK);
			output.WriteLine($"Review 500 staff in {timer.ElapsedMilliseconds} ms");
			timer.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10));
		}
		var before = await client.GetFromJsonAsync<RunPayrollResponse>($"{Previews}/{original.Id}/employees?pageSize=1", JsonOptions);
		before!.Readiness.ReviewedCount.ShouldBe(1000);

		await WithDatabaseAsync(async db =>
		{
			var id = ids[0];
			var date = new DateOnly(2026, 9, 10);
			var row = await db.Set<EmployeeAttendance>().SingleAsync(x => x.EmployeeId == id && x.AttendanceDate == date);
			row.StatusType = EmployeeAttendanceStatusType.FullDayLeave;
			await db.SaveChangesAsync();
		}, school.Tenant);
		var replacement = await CalculateAsync();
		replacement.Id.ShouldNotBe(original.Id);
		var after = await client.GetFromJsonAsync<RunPayrollResponse>($"{Previews}/{replacement.Id}/employees?pageSize=1", JsonOptions);
		after!.Readiness.ReviewedCount.ShouldBe(999);
		after.Items.Single().EmployeeId.ShouldBe(ids[0]);
		after.Items.Single().ReviewStatus.ShouldBe(ReviewStatuses.Pending);
	}

	[PayrollPostgresFact]
	public async Task Payroll_scopes_attendance_to_its_month_and_keeps_only_unchanged_reviews_on_recalculation()
	{
		const string month = "2026-04";
		var employee = await RecordAttendanceAsync(new DateOnly(2026, 4, 11));
		var other = Guid.Empty;
		var employeeCode = string.Empty;
		var otherCode = string.Empty;
		await WithDatabaseAsync(async db =>
		{
			employeeCode = await db.Set<Employee>().Where(x => x.Id == employee).Select(x => x.EmployeeCode).SingleAsync();
			var colleague = await db.Set<Employee>().Where(x => x.Id != employee && !x.EmployeeCode.StartsWith("PERF-") && x.DateOfJoining <= new DateOnly(2026, 4, 30))
				.OrderBy(x => x.EmployeeCode).Select(x => new { x.Id, x.EmployeeCode, x.DateOfJoining, x.EmployeeStatusType })
				.FirstAsync(x => x.EmployeeStatusType == EmployeeStatusType.Active);
			other = colleague.Id;
			otherCode = colleague.EmployeeCode;
			db.Set<EmployeeAttendance>().Add(new EmployeeAttendance
			{
				TenantId = TenantId, EmployeeId = other, AttendanceDate = new DateOnly(2026, 4, 12),
				StatusType = EmployeeAttendanceStatusType.Present, Remarks = "Synthetic payroll fixture"
			});
			await db.SaveChangesAsync();
		});
		await UseIndependentReviewerAsync();
		await CompleteMonthAsync(new DateOnly(2026, 4, 1));
		var original = await StartAsync(month, refresh: true);
		await ExecuteAsync(original.Id);
		var command = new PayrollRunReviewRequest
		{
			Month = month, PreviewRunId = original.Id, AcademicYearId = original.AcademicYearId,
			EmployeeIds = [employee, other], OperationId = Guid.NewGuid()
		};
		var reviewed = await Client.PostAsJsonAsync("/api/payroll/run/reviews", command);
		reviewed.StatusCode.ShouldBe(HttpStatusCode.OK, await reviewed.Content.ReadAsStringAsync());
		var before = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{original.Id}/employees?search={Uri.EscapeDataString(otherCode)}");
		var retained = before.Items.Single(x => x.EmployeeId == other);
		retained.ReviewStatus.ShouldBe(ReviewStatuses.Reviewed);

		await ChangeAttendanceAsync(new DateOnly(2026, 6, 12));
		(await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{original.Id}")).IsCurrent.ShouldBeTrue();
		(await StartAsync(month)).Id.ShouldBe(original.Id);

		await ChangeAttendanceAsync(new DateOnly(2026, 4, 11));
		(await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{original.Id}")).IsCurrent.ShouldBeFalse();
		(await Client.PostAsJsonAsync("/api/payroll/run/reviews", command)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
		var replacement = await StartAsync(month);
		await ExecuteAsync(replacement.Id);
		var after = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{replacement.Id}/employees?search={Uri.EscapeDataString(otherCode)}");
		var changed = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{replacement.Id}/employees?search={Uri.EscapeDataString(employeeCode)}");
		changed.Items.Single(x => x.EmployeeId == employee).ReviewStatus.ShouldBe(ReviewStatuses.Pending);
		var unchanged = after.Items.Single(x => x.EmployeeId == other);
		unchanged.ReviewStatus.ShouldBe(ReviewStatuses.Reviewed);
		unchanged.ReviewedAt.ShouldBe(retained.ReviewedAt);
		unchanged.ReviewedByUserId.ShouldBe(retained.ReviewedByUserId);

		var route = $"/api/payroll/run/register?month={month}&reviewState=RECHECK&includePreview=true";
		var recheck = await GetAndReadAsync<RunPayrollResponse>(route);
		recheck.PreviewLookup!.CurrentRun!.Id.ShouldBe(replacement.Id);
		recheck.PreviewLookup.CurrentRun.IsCurrent.ShouldBeTrue();
		recheck.Readiness.ReviewResetCount.ShouldBe(1);
		recheck.TotalCount.ShouldBe(1);
		recheck.Items.Single().EmployeeId.ShouldBe(employee);
		foreach (var (filter, expected) in new[]
		{
			("READY", recheck.Readiness.ReadyForReviewCount),
			("BLOCKED", recheck.Readiness.BlockedCount),
			("SUBMITTED", recheck.Readiness.SubmittedCount)
		})
		{
			var tab = await GetAndReadAsync<RunPayrollResponse>($"/api/payroll/run/register?month={month}&reviewState={filter}&pageSize=1");
			tab.TotalCount.ShouldBe(expected!.Value);
			tab.Readiness.ReviewResetCount.ShouldBe(1);
		}
		var compact = await GetAndReadAsync<RunPayrollResponse>(route + "&compact=true");
		compact.Items.ShouldBeEmpty();
		compact.PreviewLookup.ShouldNotBeNull().CurrentRun.ShouldNotBeNull().Id.ShouldBe(replacement.Id);
		var cell = compact.RegisterItems!.Single();
		cell.EmployeeId.ShouldBe(employee);
		cell.NetPay.ShouldBe(recheck.Items.Single().NetPay);
		cell.TotalEarnings.ShouldBe(recheck.Items.Single().TotalEarnings);
		cell.ReviewStatus.ShouldBe(ReviewStatuses.Pending);
		cell.HasPayrollAdjustments.ShouldBe(recheck.Items.Single().PayrollAdjustments.Count > 0);
		var detailUrl = $"/api/payroll/run/register?month={month}&pageSize=1&employeeId=";
		var detail = await GetAndReadAsync<RunPayrollResponse>(detailUrl + employee);
		detail.RegisterItems.ShouldBeNull();
		detail.Items.Single().EmployeeId.ShouldBe(employee);
		detail.PreviewRunId.ShouldBe(compact.PreviewRunId);
		detail.Readiness.EmployeeCount.ShouldBe(compact.Readiness.EmployeeCount);
		(await GetAndReadAsync<RunPayrollResponse>(detailUrl + Guid.NewGuid())).Items.ShouldBeEmpty();
		var hidden = await GetAndReadAsync<RunPayrollResponse>(route + "&search=" + Uri.EscapeDataString(otherCode));
		hidden.TotalCount.ShouldBe(0);
		hidden.Readiness.ReviewResetCount.ShouldBe(1);
		var resetPage = await GetAndReadAsync<RunPayrollResponse>(route + "&rowsOnly=true");
		resetPage.RegisterRows!.Single().EmployeeId.ShouldBe(employee);
		resetPage.PreviewLookup.ShouldBeNull();
		using var confirm = await Client.PostAsJsonAsync("/api/payroll/run/reviews", new PayrollRunReviewRequest
		{
			Month = month, PreviewRunId = replacement.Id, EmployeeIds = [employee], OperationId = Guid.NewGuid()
		});
		confirm.StatusCode.ShouldBe(HttpStatusCode.OK);
		var finished = await GetAndReadAsync<RunPayrollResponse>(route);
		finished.Readiness.ReviewResetCount.ShouldBe(0);
		finished.Items.ShouldBeEmpty();
	}
}
