using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Payroll;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterPostgresCapacity_Tests
{
	private const string LoadVariable = "HR_ATTENDANCE_REGISTER_LOAD_TEST_POSTGRES";

	[AttendanceLoadFact]
	public async Task Measures_sustained_register_load_across_pages_and_expanded_days()
	{
		int staff = Environment.GetEnvironmentVariable("HR_ATTENDANCE_REGISTER_LOAD_STAFF") switch
		{
			null or "500" => 500,
			"1000" => 1000,
			_ => throw new ArgumentException("Choose 500 or 1000 synthetic employees.")
		};
		using var factory = new LoadFactory();
		await new Scenario(factory, output, dense: true).RunLoadAsync(staff);
	}

	private sealed class AttendanceLoadFactAttribute : FactAttribute
	{
		public AttendanceLoadFactAttribute()
		{
			if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(LoadVariable)))
				Skip = $"Set {LoadVariable} to an empty, disposable loopback payroll_tests_* database.";
		}
	}

	private sealed class LoadFactory : PayrollPostgresTestFactory
	{
		protected override string ConnectionVariable => LoadVariable;
	}

	private sealed partial class Scenario
	{
		private enum Route { Direct, Filtered, Detail, EditablePresent, Correction }
		private sealed record Sample(Route Route, int Days, double Elapsed, string? Error, double? Db, double? Open);

		public async Task RunLoadAsync(int staffCount)
		{
			const int callers = 8;
			const int cycles = 5;
			const int size = 50;
			await EnsureDefaultTestUserHasTenantWideScopeAsync();
			var (first, employees) = await SeedAsync(staffCount);
			var employeeSet = employees.ToHashSet();
			var routes = (from days in new[] { 31, DateCount }
				from route in new[] { Route.Direct, Route.Filtered, Route.Detail } select (days, route)).ToArray();
			var summaries = new Dictionary<int, AttendanceRegisterSummaryDto>();
			using var commands = new SqlCommandCount(employeeSet);
			output.WriteLine($"In-process HTTP, PostgreSQL loopback, {staffCount} staff, {staffCount * markedOffsets.Length} punches, {callers} workers, {Environment.ProcessorCount} .NET processors.");
			foreach (var (days, route) in routes)
			{
				var before = commands.GroupedPunchReads;
				var tracked = commands.TrackedStaff;
				var cold = await ReadAsync(days, route, 0);
				output.WriteLine($"First {route} {days}d {cold.Elapsed:F0} ms.");
				cold.Error.ShouldBeNull();
				if (route != Route.Detail)
				{
					commands.GroupedPunchReads.ShouldBeGreaterThan(before, $"{route} {days}d should aggregate attendance in PostgreSQL.");
					commands.TrackedStaff.ShouldBe(tracked, $"{route} {days}d should not track staff during summary reads.");
				}
				if (route == Route.Direct)
				{
					// Generic table criteria narrow the items but leave authorized summary totals intact.
					var full = await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(
						$"{Url(days)}&maxResultCount=1&includeDays=false", JsonOptions);
					summaries.Add(days, full!.Summary);
				}
			}

			var initialCommands = commands.Count;
			var initialGroups = commands.GroupedPunchReads;
			var start = Stopwatch.GetTimestamp();
			var results = await Task.WhenAll(Enumerable.Range(0, callers).Select(RunWorkerAsync));
			var elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
			var samples = results.SelectMany(batch => batch).ToArray();
			Report(samples, elapsed, commands.Count - initialCommands);
			// EF diagnostics are process-wide. Check a lower bound across concurrent requests.
			var groups = commands.GroupedPunchReads - initialGroups;
			output.WriteLine($"PostgreSQL grouped attendance reads {groups}.");
			groups.ShouldBeGreaterThanOrEqualTo(samples.Count(sample => sample.Route != Route.Detail));

			async Task<Sample[]> RunWorkerAsync(int worker)
			{
				await Task.Yield();
				var samples = new List<Sample>();
				for (var step = 0; step < cycles * routes.Length; step++)
				{
					var (days, route) = routes[(step + worker) % routes.Length];
					samples.Add(await ReadAsync(days, route, worker + callers * (step / routes.Length)));
				}
				return samples.ToArray();
			}

			string Url(int days) => $"/api/hr/attendance/register/grouped?startDate={first:yyyy-MM-dd}&endDate={first.AddDays(days - 1):yyyy-MM-dd}";

			async Task<Sample> ReadAsync(int days, Route route, int index)
			{
				int offset = index % (staffCount / size) * size;
				var id = employees[index * 37 % staffCount];
				var started = Stopwatch.GetTimestamp();
				try
				{
					using var request = route switch
					{
						Route.Direct => new HttpRequestMessage(HttpMethod.Get, $"{Url(days)}&search={Uri.EscapeDataString(StaffPrefix)}&skipCount={offset}&maxResultCount={size}&includeDays=false"),
						Route.Detail => new HttpRequestMessage(HttpMethod.Get, $"{Url(days)}&employeeId={id}&maxResultCount=1&includeDays=true"),
						_ => new HttpRequestMessage(HttpMethod.Post, "/api/hr/table-query")
						{
							Content = JsonContent.Create(new
							{
								table = "hr-attendance-register", offset, size,
								query = new { startDate = first.ToString("yyyy-MM-dd"), endDate = first.AddDays(days - 1).ToString("yyyy-MM-dd"), includeDays = false },
								criteria = new { filters = new[] { new { column = "employeeName", type = "contains", value = StaffPrefix } } }
							}, options: JsonOptions)
						}
					};
					using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
					started = Stopwatch.GetTimestamp();
					using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
					var milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
					if (!response.IsSuccessStatusCode) return Failed($"HTTP {(int)response.StatusCode}");
					var page = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions);
					bool detail = route == Route.Detail;
					int marked = markedOffsets.Count(offset => offset < days);
					if (page == null || page.TotalCount != (detail ? 1 : staffCount) ||
						page.CurrentPage != (detail ? 1 : offset / size + 1) ||
						page.Items.Select(row => row.EmployeeId).Distinct().Count() != (detail ? 1 : size) ||
						page.Items.Count != (detail ? 1 : size) ||
						page.Items.Any(row => !employeeSet.Contains(row.EmployeeId) || row.RecordedDays != days ||
							row.Present != marked || row.Days.Count != (detail ? days : 0)))
						return Failed("page or attendance mismatch");
					if (detail && (page.Items[0].EmployeeId != id ||
						page.Items[0].Days.Any(day => day.EmployeeId != id) ||
						page.Items[0].Days.Select(day => day.AttendanceDate).Distinct().Count() != days ||
						!page.Items[0].Days.Any(day => day.Timing != null)))
						return Failed("detail mismatch");
					var expected = route == Route.Filtered ? summaries[days] : null;
					if (page.Summary.StaffCount != (expected?.StaffCount ?? page.TotalCount) ||
						page.Summary.Present != (expected?.Present ?? marked * page.TotalCount) ||
						page.Summary.NotMarked != (expected?.NotMarked ?? (days - marked) * page.TotalCount))
						return Failed("summary mismatch");
					return new(route, days, milliseconds, null, Timing(response, "db"), Timing(response, "db-open"));
				}
				catch (OperationCanceledException) { return Failed("timeout"); }
				catch (Exception error) { return Failed(error.GetType().Name); }

				Sample Failed(string reason) => new(route, days, Stopwatch.GetElapsedTime(started).TotalMilliseconds, reason, null, null);
			}
		}

		private void Report(Sample[] samples, double elapsed, int commands)
		{
			var failures = samples.Where(s => s.Error != null).ToArray();
			output.WriteLine($"Total {samples.Length} requests in {elapsed:F1}s, {(samples.Length - failures.Length) / elapsed:F2} successful requests/s, {commands} EF commands.");
			foreach (var group in samples.GroupBy(s => (s.Route, s.Days)))
			{
				var ok = group.Where(s => s.Error == null).ToArray();
				var timings = ok.Select(s => s.Elapsed).Order().ToArray();
				int n = group.Count(), errors = n - ok.Length, timeouts = group.Count(s => s.Error == "timeout");
				double Percentile(double p) => timings.Length == 0 ? double.NaN : timings[(int)Math.Ceiling(timings.Length * p) - 1];
				output.WriteLine($"{group.Key.Route} {group.Key.Days}d, n={n}, errors including timeouts {errors} ({(double)errors / n:P1}), timeouts {timeouts} ({(double)timeouts / n:P1}), " +
					$"p50 {Percentile(.5):F0} ms, p95 {Percentile(.95):F0} ms, p99 {Percentile(.99):F0} ms, " +
					$"mean db {ok.Average(s => s.Db)?.ToString("F1") ?? "n/a"} ms, db-open {ok.Average(s => s.Open)?.ToString("F1") ?? "n/a"} ms.");
			}
			failures.Length.ShouldBe(0, string.Join(", ", failures.GroupBy(f => f.Error).Select(g => $"{g.Key} x {g.Count()}")));
		}

		private static double? Timing(HttpResponseMessage response, string metric)
		{
			if (!response.Headers.TryGetValues("Server-Timing", out var headers)) return null;
			string prefix = $"{metric};dur=";
			foreach (var value in headers.SelectMany(h => h.Split(',', StringSplitOptions.TrimEntries)))
				if (value.StartsWith(prefix, StringComparison.Ordinal) &&
					double.TryParse(value.AsSpan(prefix.Length), CultureInfo.InvariantCulture, out var duration))
					return duration;
			return null;
		}
	}
}
