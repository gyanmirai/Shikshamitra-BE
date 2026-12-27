using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

internal sealed class ApprovalEvidenceProbe : DbCommandInterceptor
{
	internal ConcurrentQueue<(int Rows, int Tracked)> Snapshots { get; } = new();
	internal bool Enabled { get; set; }

	public override InterceptionResult DataReaderDisposing(DbCommand command, DataReaderDisposingEventData data, InterceptionResult result)
	{
		if (Enabled && command.CommandText.Contains("HR_PayrollRunItems", StringComparison.Ordinal))
			Snapshots.Enqueue((data.ReadCount, data.Context!.ChangeTracker.Entries<PayrollRunItemSnapshot>().Count()));
		return result;
	}
}

public partial class PayrollApprovalPostgres_Tests
{
	private async Task CheckPendingEvidenceAsync(string month, Guid academicYearId, int settingsVersion)
	{
		const string path = "/api/payroll/run/submissions";
		var run = await PostAsync<PayrollPreviewStatusDto>(Client, "/api/payroll/run/previews", new StartPayrollPreviewRequest
		{ Month = month, AcademicYearId = academicYearId, CommandKey = Guid.NewGuid() });
		var ids = new List<Guid>();
		await WithDatabaseAsync(async db =>
		{
			var stored = await db.PayrollPreviewRuns.SingleAsync(x => x.Id == run.Id);
			stored.Start(await db.PayrollInputRevisions.Where(x => x.Id == TenantId).Select(x => x.Revision).SingleAsync(), DateTime.UtcNow);
			var staff = await db.Set<Employee>().Where(x => x.EmployeeCode != null && x.EmployeeCode.StartsWith("HIS"))
				.OrderBy(x => x.EmployeeCode).ToListAsync();
			staff.Count.ShouldBe(500);
			foreach (var person in staff)
			{
				ids.Add(person.Id);
				var snapshot = new PayrollRunItemSnapshot(Guid.NewGuid(), TenantId, month, person.Id)
				{
					EmployeeName = person.EmployeeName, EmployeeIdentifier = person.EmployeeCode!,
					BasicSalary = 10000, GrossSalary = 10000, FullGrossSalary = 10000, NetPay = 10000,
					BasisDays = 31, PayableUnits = 31, PayableDays = 31, PresentDays = 31, TotalWorkingDays = 31,
					ProrationFactor = 1, DayCalculationMode = "total-month-days",
					EarningComponentsJson = JsonSerializer.Serialize(new[] { new RunPayrollComponentItem { Name = "Basic", Amount = 10000 } })
				};
				db.Add(snapshot);
				var item = PayrollRunProjection.ToItem(snapshot);
				db.Add(new PayrollPreviewEmployee(Guid.NewGuid(), TenantId, run.Id, person.Id, item.EmployeeName,
					item.EmployeeIdentifier, JsonSerializer.Serialize(item), item.PayableDays, item.NetPay));
			}
			stored.Complete(JsonSerializer.Serialize(new RunPayrollReadinessSummary { Month = month }), DateTime.UtcNow);
		});
		await PostAsync<PayrollLockResponse>(Client, "/api/payroll/run/reviews",
			new PayrollRunReviewRequest { Month = month, AcademicYearId = academicYearId, PreviewRunId = run.Id, EmployeeIds = ids });
		var large = await SubmitAsync(ids.Take(372));
		var historyUrl = $"{path}/page?month={month}&academicYearId={academicYearId}&size=25";
		var staffUrl = $"{path}/{large.Id}/staff?size=25&search=HIS00";
		var before = factory.Barrier.ReadCounts.Selects;
		var initial = await GetAndReadAsync<PayrollSubmissionPageDto>(historyUrl);
		var initialReads = factory.Barrier.ReadCounts.Selects - before;
		initial.Items.Single(x => x.Id == large.Id).IsStale.ShouldBeFalse();
		foreach (var group in ids.Skip(372).Chunk(16)) await SubmitAsync(group);

		var probe = factory.EvidenceProbe;
		probe.Enabled = true;
		var detail = await GetAndReadAsync<PayrollSubmissionStaffPageDto>(staffUrl);
		detail.Items.Count.ShouldBe(25);
		detail.TotalCount.ShouldBe(100);
		detail.Submission.IsStale.ShouldBeFalse();
		before = factory.Barrier.ReadCounts.Selects;
		var page = await GetAndReadAsync<PayrollSubmissionPageDto>(historyUrl);
		var reads = factory.Barrier.ReadCounts.Selects - before;
		probe.Enabled = false;
		page.Summary.PendingApprovals.ShouldBe(9);
		page.Items.ShouldAllBe(row => !row.IsStale);
		output.WriteLine($"Pending approvals 1 batch reads={initialReads} 9 batches reads={reads} " +
			$"snapshotMaxReads={probe.Snapshots.Max(x => x.Rows)} trackedMax={probe.Snapshots.Max(x => x.Tracked)}");
		if (Environment.GetEnvironmentVariable("PAYROLL_APPROVAL_BENCHMARK") == "1")
		{
			await MeasureAsync("staff", staffUrl);
			await MeasureAsync("history", historyUrl);
		}

		// A changed snapshot outside the search still invalidates the entire batch, but no neighboring batch.
		await WithDatabaseAsync(async db =>
			(await db.Set<PayrollRunItemSnapshot>().SingleAsync(x => x.EmployeeId == ids[371] && x.MonthYear == month)).MarkPending());
		(await GetAndReadAsync<PayrollSubmissionStaffPageDto>(staffUrl)).Submission.IsStale.ShouldBeTrue();
		var changed = await GetAndReadAsync<PayrollSubmissionPageDto>(historyUrl);
		changed.Items.Single(x => x.IsStale).Id.ShouldBe(large.Id);
		// EF counts the final unsuccessful Read() as well.
		probe.Snapshots.ShouldAllBe(x => x.Rows <= 129 && x.Tracked == 0);
		reads.ShouldBeLessThanOrEqualTo(initialReads + 12, "One extra evidence chunk should cover all eight small batches.");

		Task<PayrollSubmissionDto> SubmitAsync(IEnumerable<Guid> employees) =>
			PostAsync<PayrollSubmissionDto>(Client, path, new SubmitPayrollCommand
			{
				Month = month, AcademicYearId = academicYearId, PreviewRunId = run.Id, EmployeeIds = employees.ToList(),
				ExpectedSettingsVersion = settingsVersion, CommandKey = Guid.NewGuid()
			});

		async Task MeasureAsync(string name, string url)
		{
			var times = new List<double>();
			for (var i = 0; i < 10; i++)
				times.AddRange(await Task.WhenAll(SampleAsync(), SampleAsync()));
			times.Sort();
			double P(double percentile) => times[(int)Math.Ceiling(percentile * times.Count) - 1];
			output.WriteLine($"Pending {name} n={times.Count} concurrency=2 p50={P(.50):F1} p95={P(.95):F1} p99={P(.99):F1} errors=0 timeouts=0");

			async Task<double> SampleAsync()
			{
				var watch = Stopwatch.StartNew();
				using var response = await Client.GetAsync(url);
				response.EnsureSuccessStatusCode();
				await response.Content.ReadAsByteArrayAsync();
				return watch.Elapsed.TotalMilliseconds;
			}
		}
	}
}
