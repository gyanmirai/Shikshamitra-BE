using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Dashboard;
using Shouldly;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterPostgresCapacity_Tests
{
	private const string DashboardVariable = "HR_ATTENDANCE_DASHBOARD_TEST_POSTGRES";

	[AttendanceRegisterCapacityPostgresFact(DashboardVariable)]
	public async Task Dashboard_counts_and_staff_search_should_avoid_full_punch_reads()
	{
		using var factory = new AttendanceRegisterCapacityPostgresFactory(DashboardVariable);
		await new Scenario(factory, output).MeasureDashboardAsync();
	}

	private sealed partial class Scenario
	{
		public async Task MeasureDashboardAsync()
		{
			await EnsureDefaultTestUserHasTenantWideScopeAsync();
			var date = SeededAttendanceCalendar.WorkingDay;
			var (_, staff) = await SeedAsync(StaffCount, start: date.AddDays(-4), punchOffsets: [0, 1, 2, 3, 4]);
			using var commands = new SqlCommandCount();
			await MeasureAsync("attendance", $"attendance?date={date:yyyy-MM-dd}");
			await MeasureAsync("staff", $"staff?date={date:yyyy-MM-dd}&search=cap0421&maxResultCount=1");
			commands.FullPunchReads.ShouldBe(0);

			async Task MeasureAsync(string route, string query)
			{
				var before = commands.Count;
				var first = await SampleAsync();
				var firstCommands = commands.Count - before;
				var times = new double[Samples * 4];
				for (var i = 0; i < Samples; i++)
					(await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SampleAsync()))).CopyTo(times, i * 4);
				Array.Sort(times);
				double Quantile(double fraction) => times[(int)Math.Ceiling(times.Length * fraction) - 1];
				output.WriteLine($"Dashboard {route}, {StaffCount} staff, first {first:F1} ms ({firstCommands} commands), " +
					$"4 readers, warm n={times.Length}, p50 {Quantile(.50):F1} ms, p95 {Quantile(.95):F1} ms, " +
					$"p99 {Quantile(.99):F1} ms, errors 0, timeouts 0.");

				async Task<double> SampleAsync()
				{
					var start = Stopwatch.GetTimestamp();
					using var response = await Client.GetAsync($"/api/hr/dashboard/{query}");
					var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
					response.EnsureSuccessStatusCode();
					if (route == "attendance")
					{
						var result = (await response.Content.ReadFromJsonAsync<HRAttendanceDashboardDto>(JsonOptions))!;
						result.Trend.Count.ShouldBe(7);
						result.Trend.TakeLast(5).ShouldAllBe(x => x.Present >= StaffCount);
						result.Summary.Present.ShouldBe(result.Trend[^1].Present);
					}
					else
					{
						var result = (await response.Content.ReadFromJsonAsync<HRDashboardStaffPageDto>(JsonOptions))!;
						result.TotalCount.ShouldBe(1);
						var row = result.Items.Single();
						row.EmployeeId.ShouldBe(staff[421]);
						row.Status.ShouldBe(HRDashboardDailyStatus.Present);
						row.TimeIn.ShouldNotBeNull();
						row.TimeOut.ShouldNotBeNull();
					}
					return elapsed;
				}
			}
		}
	}
}
