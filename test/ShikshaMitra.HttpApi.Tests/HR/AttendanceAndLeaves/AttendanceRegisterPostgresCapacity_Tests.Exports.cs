using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Reports;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterPostgresCapacity_Tests
{
	private const string ExportDatabase = "HR_ATTENDANCE_EXPORT_TEST_POSTGRES";

	[AttendanceRegisterCapacityPostgresFact(ExportDatabase)]
	public async Task Export_preserves_school_clocks_and_gives_other_schools_a_turn()
	{
		using var factory = new AttendanceRegisterCapacityPostgresFactory(ExportDatabase);
		await new Scenario(factory, output, dense: true, exports: true).ExportAsync();
	}

	private sealed partial class Scenario
	{
		public async Task ExportAsync()
		{
			using var east = Factory.CreateClient();
			using var west = Factory.CreateClient();
			var count = Environment.GetEnvironmentVariable("HR_ATTENDANCE_EXPORT_WIDE") == "1" ? 200 : 12;
			var school = await CreateSchoolAsync(east, "East", count: count);
			await CreateSchoolAsync(west, "West", count: 2);
			const string runs = "/api/hr/reports/runs";
			const string tables = "/api/hr/table-exports";
			var start = school.First;
			var end = start.AddDays(279);
			using (var commands = new SqlCommandCount(trackPunches: true))
			{
				using var details = await east.GetAsync(
					$"/api/hr/attendance/register/grouped?startDate={start:yyyy-MM-dd}&endDate={start.AddDays(30):yyyy-MM-dd}&maxResultCount=10&includeDays=true");
				details.EnsureSuccessStatusCode();
				commands.FullPunchReads.ShouldBeGreaterThan(0);
				commands.TrackedPunches.ShouldBe(0);
			}
			var request = new
			{
				templateId = "builtin:in-out", revision = 1,
				parameters = new { period = "custom", fromDate = start, toDate = end, departments = new[] { "Arts", "Science" } }
			};
			Guid capture;
			using (var scope = Factory.Services.CreateScope())
			using (var stop = new CancellationTokenSource())
			using (var wake = new SemaphoreSlim(0))
			{
				var queue = scope.ServiceProvider.GetRequiredService<IHrReportingQueue>();
				var listener = queue.ListenAsync(() => wake.Release(), stop.Token);
				try
				{
					// A scan on subscription recovers a backlog. A committed request must wake it again.
					(await wake.WaitAsync(TimeSpan.FromSeconds(10))).ShouldBeTrue();
					capture = await CreateAsync(east, runs, request);
					(await wake.WaitAsync(TimeSpan.FromSeconds(10))).ShouldBeTrue();
				}
				finally
				{
					await stop.CancelAsync();
					try { await listener; }
					catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
				}
			}
			var register = new
			{
				table = "hr-attendance-register", query = new { startDate = start, endDate = end, includeDays = true },
				columns = new[] { new { id = "employeeName", label = "Staff" }, new { id = "present", label = "Attendance" } }
			};
			var queued = await CreateAsync(east, tables, register);
			var cancelled = await CreateAsync(east, tables, register);
			var fourth = await CreateAsync(east, tables, register);
			using var rejected = await east.PostAsJsonAsync(tables, register);
			rejected.IsSuccessStatusCode.ShouldBeFalse();
			var other = await CreateAsync(west, tables, register);
			(await east.PostAsync($"{tables}/{cancelled}/cancel", null)).EnsureSuccessStatusCode();
			(await east.PostAsync($"{tables}/{fourth}/cancel", null)).EnsureSuccessStatusCode();

			await DispatchAsync();
			var result = (await east.GetFromJsonAsync<HrReportRunDto>($"{runs}/{capture}", JsonOptions))!;
			result.Status.ShouldBe("Completed", result.ErrorMessage);
			result.RowCount.ShouldBe(count * 280);
			result.Columns.Count.ShouldBe(9);
			await DispatchAsync();
			(await west.GetFromJsonAsync<HrTableExportStatus>($"{tables}/{other}", JsonOptions))!.RowCount.ShouldBe(2);
			(await east.GetFromJsonAsync<HrTableExportStatus>($"{tables}/{queued}", JsonOptions))!.Status.ShouldBe("Queued");
			(await east.GetAsync($"{tables}/{other}/download")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			await DispatchAsync();
			(await east.GetFromJsonAsync<HrTableExportStatus>($"{tables}/{cancelled}", JsonOptions))!.Status.ShouldBe("Cancelled");
			using (var summary = new XLWorkbook(new MemoryStream(await east.GetByteArrayAsync($"{tables}/{queued}/download"))))
				summary.Worksheet(1).Cell(6, 2).GetDouble().ShouldBe(200);

			var filtered = await CreateAsync(east, tables, new
			{
				table = "hr-generated-report",
				columns = result.Columns.Select(x => new { x.Id, x.Label }),
				query = new
				{
					runId = capture,
					criteria = new
					{
						filters = new[] { new { column = "classification", type = "equals", value = "Present" } },
						sorts = new[] { new { column = "employeeCode", direction = "desc" }, new { column = "attendanceDate", direction = "asc" } }
					}
				}
			});
			await DispatchAsync();
			var status = (await east.GetFromJsonAsync<HrTableExportStatus>($"{tables}/{filtered}", JsonOptions))!;
			status.Status.ShouldBe("Completed", status.Error);
			status.RowCount.ShouldBe(count * 200);
			using var workbook = new XLWorkbook(new MemoryStream(await east.GetByteArrayAsync($"{tables}/{filtered}/download")));
			var sheet = workbook.Worksheet(1);
			for (var i = 0; i < status.RowCount; i++)
			{
				var row = sheet.Row(6 + i);
				var day = start.AddDays(markedOffsets[i % 200]);
				row.Cell(1).GetDateTime().ShouldBe(day.ToDateTime(TimeOnly.MinValue));
				row.Cell(2).GetString().ShouldBe($"CAP{count - 1 - i / 200:D4}");
				row.Cell(3).GetString().ShouldStartWith("East ");
				row.Cell(5).GetDateTime().ShouldBe(day.ToDateTime(new TimeOnly(9, 5)));
				row.Cell(6).GetDateTime().ShouldBe(day.ToDateTime(new TimeOnly(17, 0)));
				row.Cell(7).GetDouble().ShouldBe(475d / 60, 0.00001);
			}
		}

		private async Task<Guid> CreateAsync(HttpClient client, string url, object body)
		{
			using var response = await client.PostAsJsonAsync(url, body, JsonOptions);
			response.EnsureSuccessStatusCode();
			return (await response.Content.ReadFromJsonAsync<HrTableExportStatus>(JsonOptions))!.Id;
		}

		private async Task DispatchAsync()
		{
			using var scope = Factory.Services.CreateScope();
			var worker = scope.ServiceProvider.GetRequiredService<HrReportingDispatchJob>();
			var started = Stopwatch.GetTimestamp();
			await worker.ExecuteAsync(new());
			output.WriteLine($"Report dispatch took {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
		}
	}
}
