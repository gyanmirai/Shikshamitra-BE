using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

public partial class PayrollPreviewPostgres_Tests
{
	private async Task MeasureRecalculationAsync(string month, PayrollPreviewStatusDto previous, RunPayrollItem changed, RunPayrollItem unchanged)
	{
		var adjustment = new PayrollAdjustment(Guid.NewGuid(), TenantId, month, changed.EmployeeId, "One-time deduction",
			125m, false, "Synthetic recalculation");
		await WithDatabaseAsync(async db =>
		{
			db.Add(adjustment);
			await db.SaveChangesAsync();
		});
		var run = await StartAsync(month);
		run.Id.ShouldNotBe(previous.Id);
		factory.Barrier.AdjustmentRosterSize = run.EmployeeCount;
		var before = factory.Barrier.CalculationCommands;
		var selects = factory.Barrier.ReadCounts.Selects;
		var started = Stopwatch.GetTimestamp();
		await ExecuteAsync(run.Id);
		var elapsed = Stopwatch.GetElapsedTime(started);
		var after = factory.Barrier.CalculationCommands;
		var updates = after.RunUpdates - before.RunUpdates;
		output.WriteLine($"PERFORMANCE: one correction, {run.EmployeeCount} employees, {elapsed.TotalSeconds:F3}s, " +
			$"SELECTs={factory.Barrier.ReadCounts.Selects - selects}, shifts={after.Shifts - before.Shifts}, " +
			$"roster adjustment reads={after.Adjustments - before.Adjustments}, run updates={updates}");
		var status = await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{run.Id}");
		status.Status.ShouldBe("SUCCEEDED", status.ErrorMessage);
		status.CompletedEmployees.ShouldBe(previous.EmployeeCount);
		status.IsCurrent.ShouldBeTrue();
		(after.Shifts - before.Shifts).ShouldBe(1);
		(after.Adjustments - before.Adjustments).ShouldBe(2);
		// Start, final count, completion and at most one intermediate write per second.
		updates.ShouldBeInRange(3, 3 + (int)elapsed.TotalSeconds);
		elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(60));
		await AssertAttendanceEvidenceAsync(month);
		var page = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{run.Id}/employees?pageSize=50&search=PayrollPerf");
		page.Items.Single(x => x.EmployeeId == changed.EmployeeId).PayrollAdjustments
			.Single(x => x.Id == adjustment.Id).Amount.ShouldBe(125m);
		page.Items.Single(x => x.EmployeeId == unchanged.EmployeeId).NetPay.ShouldBe(unchanged.NetPay);
		if (Environment.GetEnvironmentVariable("PAYROLL_DIRECT_LOCK_ROSTER") == "1")
			await MeasureDirectLockAsync(month);
	}

	private async Task MeasureInteractiveAsync(string month, PayrollPreviewStatusDto run)
	{
		const int concurrency = 4;
		const int rounds = 25;
		var register = $"/api/payroll/run/register?month={month}";
		var preview = $"{Previews}/{run.Id}";
		foreach (var endpoint in new[] { "register-compact", "start-reuse", "status", "page", "register-rows", "register" })
		{
			async Task<double> SampleAsync(int index)
			{
				var page = index % (run.EmployeeCount / 25);
				var path = endpoint switch
				{
					"status" => preview,
					"page" => $"{preview}/employees?pageSize=25&page={page}",
					"register-compact" => $"{register}&compact=true&includePreview=true&page={page}",
					"register-rows" => $"{register}&rowsOnly=true&page={page}",
					_ => $"{register}&page={page}"
				};
				var started = Stopwatch.GetTimestamp();
				// HttpClient buffers the entire response by default. Validate outside the timer.
				using var response = endpoint == "start-reuse"
					? await Client.PostAsJsonAsync(Previews, new { month })
					: await Client.GetAsync(path);
				var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
				response.StatusCode.ShouldBe(endpoint == "start-reuse" ? HttpStatusCode.Accepted : HttpStatusCode.OK);
				if (endpoint is "start-reuse" or "status")
				{
					var status = (await response.Content.ReadFromJsonAsync<PayrollPreviewStatusDto>(JsonOptions))!;
					status.Id.ShouldBe(run.Id);
					status.Status.ShouldBe("SUCCEEDED");
					status.IsCurrent.ShouldBeTrue();
				}
				else
				{
					var result = (await response.Content.ReadFromJsonAsync<RunPayrollResponse>(JsonOptions))!;
					result.PreviewRunId.ShouldBe(run.Id);
					result.CurrentPage.ShouldBe(page);
					if (endpoint != "register-rows") result.TotalCount.ShouldBe(run.EmployeeCount);
					if (endpoint == "register-compact")
					{
						result.PreviewLookup!.CurrentRun!.Id.ShouldBe(run.Id);
						result.IsCurrent.ShouldBeTrue();
						result.Readiness.EmployeeCount.ShouldBe(run.EmployeeCount);
						result.RegisterItems!.Count.ShouldBe(25);
						result.Items.ShouldBeEmpty();
					}
					else if (endpoint == "register-rows") result.RegisterRows!.Count.ShouldBe(25);
					else result.Items.Count.ShouldBe(25);
				}
				return elapsed;
			}

			var warmup = await SampleAsync(0);
			var samples = new double[rounds * concurrency];
			for (var offset = 0; offset < samples.Length; offset += concurrency)
			{
				var batch = await Task.WhenAll(Enumerable.Range(offset, concurrency).Select(SampleAsync));
				batch.CopyTo(samples, offset);
			}
			Array.Sort(samples);
			double Percentile(int p) => samples[(int)Math.Ceiling(samples.Length * p / 100d) - 1];
			output.WriteLine($"PERFORMANCE TestServer {month} staff={run.EmployeeCount} endpoint={endpoint} " +
				$"warmup={warmup:F1}ms n={samples.Length} concurrency={concurrency} errors=0 timeouts=0 " +
				$"p50={Percentile(50):F1}ms p95={Percentile(95):F1}ms p99={Percentile(99):F1}ms");
			Percentile(95).ShouldBeLessThan(1000, endpoint);
		}
	}
}
