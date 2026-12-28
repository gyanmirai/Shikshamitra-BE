using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

public partial class PayrollPreviewPostgres_Tests
{
	private const string ScaleMonth = "2026-09";
	private const int Rounds = 200;
	private sealed record School(Guid Tenant, string User, HashSet<Guid> Employees);
	private sealed record Setup(School First, School Second, Guid Employee, DateTime Month, Guid Bank);
	private sealed record Timing(string Route, double Milliseconds);

	internal async Task ExerciseReplicasAsync(PayrollPeer peer)
	{
		var pid = await peer.ExchangeAsync(Environment.ProcessId);
		pid.ShouldNotBe(Environment.ProcessId);
		output.WriteLine($"API process {Environment.ProcessId}, peer {pid}");
		var setup = await peer.ShareAsync(PrepareAsync);
		using var first = Operator(setup.First);
		using var second = Operator(setup.Second);
		await peer.BarrierAsync("start");
		var runs = await Task.WhenAll(Start(first), Start(second));
		runs.ShouldBe(await peer.ExchangeAsync(runs));
		runs.Distinct().Count().ShouldBe(2);

		var worker = Stopwatch.StartNew();
		if (peer.Primary) await ExecuteAsync(runs[0], setup.First.Tenant);
		else await ExecuteAsync(runs[1], setup.Second.Tenant);
		var elapsed = worker.ElapsedMilliseconds;
		var other = await peer.ExchangeAsync(elapsed);
		if (peer.Primary) output.WriteLine($"Workers: 1,000 staff {elapsed}ms, 275 staff {other}ms");
		await VerifyIsolation(first, runs[0], runs[1]);
		await VerifyIsolation(second, runs[1], runs[0]);
		await peer.BarrierAsync("warmup");

		var timings = new List<Timing>();
		async Task Round(int round)
		{
			var samples = await Task.WhenAll(
				Page(first, runs[0], setup.First, round),
				Page(second, runs[1], setup.Second, round),
				CorrectAsync(setup, $"{Environment.ProcessId}-{round}", locked: false));
			timings.AddRange(samples);
		}
		await Round(0);
		var cold = await peer.ExchangeAsync(timings.ToArray());
		if (peer.Primary) Report("First", timings.Concat(cold));
		timings.Clear();
		var duration = Stopwatch.StartNew();
		for (var round = 1; round <= Rounds; round++)
			await Round(round);
		var remote = await peer.ExchangeAsync(timings.ToArray());
		if (peer.Primary)
		{
			output.WriteLine($"Two hosts completed {Rounds * 6} requests in {duration.Elapsed.TotalSeconds:F1}s.");
			Report("Sustained", timings.Concat(remote));
		}
		await WithDatabaseAsync(async db =>
		{
			var date = DateOnly.FromDateTime(setup.Month);
			var mark = await db.Set<EmployeeAttendance>().SingleAsync(x =>
				x.EmployeeId == setup.Employee && x.AttendanceDate == date);
			mark.Remarks.ShouldBeOneOf($"{Environment.ProcessId}-{Rounds}", $"{pid}-{Rounds}");
		});
		await peer.BarrierAsync("corrections");

		async Task<RunPayrollRequest> ReviewAsync()
		{
			var scenario = new EsiPayrollWorkflowScenario(Factory);
			var preview = await scenario.CalculateAsync(setup.Month);
			await scenario.ReviewAsync(preview.Id, setup.Employee, setup.Month);
			return new RunPayrollRequest
			{
				Month = setup.Month.ToString("yyyy-MM"), PreviewRunId = preview.Id,
				EmployeeIds = [setup.Employee], OperationId = Guid.NewGuid(), BankAccountId = setup.Bank
			};
		}

		// A change to paid time on one process must invalidate the other process's reviewed figures.
		var stale = await peer.ShareAsync(ReviewAsync);
		if (!peer.Primary) await MarkAbsentAsync(setup);
		await peer.BarrierAsync("changed");
		using (var rejected = await Client.PostAsJsonAsync("/api/payroll/run", stale))
		{
			rejected.StatusCode.ShouldBe(HttpStatusCode.Conflict);
			(await rejected.Content.ReadAsStringAsync()).ShouldContain("PAYROLL_PREVIEW_STALE");
		}
		await peer.BarrierAsync("stale");
		var command = await peer.ShareAsync(ReviewAsync);
		command.PreviewRunId.ShouldNotBe(stale.PreviewRunId);
		await peer.BarrierAsync("issue");
		await IssueAsync(command);
		await peer.BarrierAsync("committed");
		await Task.WhenAll(IssueAsync(command), CorrectAsync(setup, "post-lock", locked: true));
		await peer.BarrierAsync("replayed");
		await AssertIssuanceAsync(setup, command);
		await peer.BarrierAsync("verified");
	}

	private async Task<Setup> PrepareAsync()
	{
		async Task<School> Seed(int count, int batch)
		{
			using var client = Factory.CreateClient();
			var school = await SeedSchoolAsync(client, count, batch);
			return new(school.Tenant, client.DefaultRequestHeaders.GetValues(TestAuthHandler.TestUserIdHeader).Single(),
				school.Employees.ToHashSet());
		}

		var first = await Seed(1000, 8400);
		var second = await Seed(275, 9500);
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(Factory);
		var today = DateTime.UtcNow;
		var month = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "PeerPayroll", dateOfJoining: month);
		var scenario = new EsiPayrollWorkflowScenario(Factory);
		await scenario.ConfigureAsync(true);
		await scenario.EnrollAsync(employee.Id, null);
		await scenario.SaveCompensationAsync(employee.Id, month, "GROSS", 10000m);
		using var activation = await scenario.ActivateAsync(employee.Id);
		await EsiPayrollWorkflowScenario.RequireSuccess(activation);
		await scenario.SeedAttendanceAsync(employee.Id, month);
		return new(first, second, employee.Id, month, await PayrollTestHelper.CreatePayrollBankForMonthAsync(Factory, Client, month));
	}

	private HttpClient Operator(School school)
	{
		var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, school.Tenant.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, school.User);
		return client;
	}

	private static async Task<Guid> Start(HttpClient client)
	{
		using var response = await client.PostAsJsonAsync(Previews, new { month = ScaleMonth });
		response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
		return (await response.Content.ReadFromJsonAsync<PayrollPreviewStatusDto>(JsonOptions))!.Id;
	}

	private static async Task VerifyIsolation(HttpClient client, Guid run, Guid foreign)
	{
		var status = await client.GetFromJsonAsync<PayrollPreviewStatusDto>($"{Previews}/{run}", JsonOptions);
		status!.Status.ShouldBe("SUCCEEDED", status.ErrorCode);
		using var denied = await client.GetAsync($"{Previews}/{foreign}/employees");
		await denied.ShouldDenyWithoutDataAsync("employeeCount");
	}

	private static async Task<Timing> Page(HttpClient client, Guid run, School school, int round)
	{
		var count = school.Employees.Count;
		var page = round % ((count + 99) / 100);
		var watch = Stopwatch.StartNew();
		using var result = await client.GetAsync($"{Previews}/{run}/employees?pageSize=100&page={page}");
		var duration = watch.Elapsed.TotalMilliseconds;
		result.EnsureSuccessStatusCode();
		var rows = await result.Content.ReadFromJsonAsync<RunPayrollResponse>(JsonOptions);
		rows!.TotalCount.ShouldBe(count);
		rows.Items.Count.ShouldBe(Math.Min(100, count - page * 100));
		rows.Items.ShouldAllBe(row => school.Employees.Contains(row.EmployeeId));
		return new($"preview-{count}", duration);
	}

	private async Task<Timing> CorrectAsync(Setup setup, string note, bool locked)
	{
		var request = new
		{
			employeeId = setup.Employee, attendanceDate = setup.Month.ToString("yyyy-MM-dd"),
			inPunchEdit = new { operation = "keep" }, outPunchEdit = new { operation = "keep" },
			remarks = note, reason = "Synthetic cross-host correction"
		};
		var watch = Stopwatch.StartNew();
		using var response = await Client.PostAsJsonAsync("/api/hr/attendance/register/adjust", request);
		var duration = watch.Elapsed.TotalMilliseconds;
		response.EnsureSuccessStatusCode();
		var result = await response.Content.ReadFromJsonAsync<AttendanceRegisterAdjustmentResult>(JsonOptions);
		var row = result!.Rows.Single();
		row.EmployeeId.ShouldBe(setup.Employee);
		row.Updated.ShouldBe(!locked, row.ReasonCode ?? row.Reason);
		if (locked) row.Reason!.ShouldContain("payroll", Case.Insensitive);
		return new("attendance-adjust", duration);
	}

	private async Task MarkAbsentAsync(Setup setup)
	{
		using var response = await Client.PostAsJsonAsync("/api/hr/attendance/register/adjust", new
		{
			employeeId = setup.Employee, attendanceDate = setup.Month.ToString("yyyy-MM-dd"),
			statusWire = "ABSENT", remarks = "Approved correction", reason = "Cross-host paid time correction",
			inPunchEdit = new { operation = "clear" }, outPunchEdit = new { operation = "clear" }
		});
		response.EnsureSuccessStatusCode();
		var result = await response.Content.ReadFromJsonAsync<AttendanceRegisterAdjustmentResult>(JsonOptions);
		result!.Rows.Single().Updated.ShouldBeTrue(result.Rows.Single().Reason);
	}

	private async Task IssueAsync(RunPayrollRequest command)
	{
		using var response = await Client.PostAsJsonAsync("/api/payroll/run", command);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var result = await response.Content.ReadFromJsonAsync<PayrollLockResponse>(JsonOptions);
		result!.EmployeesProcessed.ShouldBe(1);
		result.EmployeesFailed.ShouldBe(0);
		result.EmployeesSkipped.ShouldBe(0);
	}

	private Task AssertIssuanceAsync(Setup setup, RunPayrollRequest command) => WithDatabaseAsync(async db =>
	{
		var employee = setup.Employee;
		var date = DateOnly.FromDateTime(setup.Month);
		var row = await db.Set<EmployeeAttendance>().SingleAsync(x => x.EmployeeId == employee && x.AttendanceDate == date);
		row.Remarks.ShouldBe("Approved correction");
		row.StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
		var item = await db.Set<PayrollRunItemSnapshot>().SingleAsync(x => x.EmployeeId == employee && x.MonthYear == command.Month);
		item.IsLocked.ShouldBeTrue();
		var slip = await db.Set<SalarySlip>().SingleAsync(x => x.EmployeeId == employee && x.MonthYear == command.Month);
		slip.NetSalary.ShouldBe(item.NetPay);
		slip.Status.ShouldBe(SalarySlipStatus.Finalized);
		(await db.Set<PayslipDocument>().CountAsync(x => x.EmployeeId == employee && x.MonthYear == command.Month)).ShouldBe(1);
		(await db.Set<PayrollCommandReceipt>().CountAsync(x => x.Key == command.OperationId)).ShouldBe(1);
	});

	private void Report(string phase, IEnumerable<Timing> timings)
	{
		foreach (var route in timings.GroupBy(x => x.Route))
		{
			var times = route.Select(x => x.Milliseconds).Order().ToArray();
			double Percentile(double fraction) => times[(int)Math.Ceiling(times.Length * fraction) - 1];
			output.WriteLine($"{phase} {route.Key} n={times.Length} p50={Percentile(.5):F1} p95={Percentile(.95):F1} p99={Percentile(.99):F1} ms");
		}
	}
}
