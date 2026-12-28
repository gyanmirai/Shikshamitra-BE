using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Application.Dtos;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceDeviceEventApi_Tests;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterPostgresCapacity_Tests
{
	[PayrollPostgresFact]
	public async Task Multi_school_device_checkout_preserves_marks_and_receipts()
	{
		using var first = new PayrollPostgresTestFactory();
		using var second = new AttachedFactory();
		await new Scenario(first, output).MeasureCheckoutAsync(second);
	}

	private sealed partial class Scenario
	{
		private sealed record Gate(int Index, School School, HttpClient Peer, Guid[] Staff)
		{
			public HttpClient Host(int lane) => (Index + lane) % 2 == 0 ? School.Client : Peer;
		}

		private sealed record Checkout(int School, double Ms, double Lag, string? Error, AttendanceDeviceEventDto[] Rows, TimeSpan? RetryAfter = null)
		{
			public double OverlappingPauseMs { get; init; }
		}

		internal async Task MeasureCheckoutAsync(ShikshaMitraApiTestFactory peer)
		{
			var mode = Environment.GetEnvironmentVariable("HR_ATTENDANCE_DEVICE_GATES");
			var wide = mode == "100";
			var compare = mode == "compare";
			var single = mode == "3" || compare;
			var schools = wide ? 100 : 20;
			var population = single ? 500 : wide ? 50 : 551;
			var overload = !single && !wide && Environment.GetEnvironmentVariable("HR_ATTENDANCE_DEVICE_OVERLOAD") == "1";
			var active = compare ? 126 : single ? 96 : wide ? 40 : overload ? 285 : 260;
			var gates = new List<Gate>();
			for (var index = 0; index < schools; index++)
			{
				var school = await CreateSchoolAsync(Factory.CreateClient(), $"Gate{index}", Date, population);
				var other = peer.CreateClient();
				foreach (var header in new[] { TestAuthHandler.TestTenantIdHeader, TestAuthHandler.TestUserIdHeader })
					other.DefaultRequestHeaders.Add(header, school.Client.DefaultRequestHeaders.GetValues(header));
				gates.Add(new(index, school, other, school.Staff.Take(active).ToArray()));
			}
			output.WriteLine($"In-process HTTP, loopback PostgreSQL, 2 hosts, {schools} schools x {population} staff, " +
				$"server GC={GCSettings.IsServerGC}, processors={Environment.ProcessorCount}.");

			// Use identical external references across schools. Prime both hosts before recording warm work.
			foreach (var group in gates.Chunk(5))
			foreach (var chunk in Enumerable.Range(0, active).Chunk(100))
			{
				var arrivals = await Task.WhenAll(group.Select(g => SendPunchesAsync(g, g.Host(0), chunk[0], chunk.Length, arrival: true)));
				foreach (var arrival in arrivals) arrival.Error.ShouldBeNull();
			}

			var offset = 0;
			// Exercise the same query shapes as the timed requests on both hosts.
			if (single) await MeasureAsync("warmup", 5, 1, 5);
			else await MeasureAsync("warmup", 5, 5, 1);
			var roundsPerGate = wide || single ? 10 : 5;
			if (compare)
			{
				await MeasureAsync("three gates", schools, 1, roundsPerGate, paced: true, lanes: 3);
				await MeasureAsync("two gates", schools, 1, roundsPerGate, paced: true, lanes: 2);
				// Match two gates at 20 punches/s across the same 20 schools.
				await MeasureAsync("three gates fixed load", schools, 1, roundsPerGate, paced: true, lanes: 3, periodMs: 3000);
				await MeasureAsync("one gate", schools, 1, roundsPerGate, paced: true);
			}
			else
			{
				await MeasureAsync("one gate", schools, 1, roundsPerGate, paced: true);
				await MeasureAsync("two gates", schools, 1, roundsPerGate, paced: true, lanes: 2);
				if (single) await MeasureAsync("three gates", schools, 1, roundsPerGate, paced: true, lanes: 3);
			}
			if (single)
				await MeasureAsync("simultaneous", schools, 1, roundsPerGate, lanes: 3);
			else if (!wide)
			{
				await MeasureAsync("synchronized", 5, 5, 4);
				await MeasureAsync("synchronized", 10, 5, 4);
				await MeasureAsync("sustained", 20, 5, 30);
			}
			var batchStart = offset;
			var batchSize = single ? 1 : wide ? 5 : 50;
			var batches = await MeasureAsync("batch", 20, batchSize, 1);
			if (!wide && overload) await MeasureAsync("overload", 20, 5, 1, lanes: 5, spacingMs: 150);
			offset.ShouldBe(active);

			foreach (var gate in gates)
			{
				var replay = await SendPunchesAsync(gate, gate.Host(1), batchStart, batchSize);
				replay.Error.ShouldBeNull();
				var original = batches.Single(x => x.School == gate.Index);
				replay.Rows.Select(x => (x.Id, x.BatchId)).ShouldBe(original.Rows.Select(x => (x.Id, x.BatchId)));
				var tenant = Guid.Parse(gate.School.Client.DefaultRequestHeaders.GetValues(TestAuthHandler.TestTenantIdHeader).Single());
				await AssertTimetableMatchesAsync(Date, gate.Staff, tenant);
				var history = await gate.School.Client.GetFromJsonAsync<PagedResultDto<AttendanceDeviceEventDto>>(
					$"{AttendanceDeviceEventApi_Tests.Route}?status=applied&maxResultCount=100", JsonOptions);
				history!.TotalCount.ShouldBe(2 * active);
				history.Items.ShouldAllBe(x => gate.School.Staff.Contains(x.EmployeeId!.Value) && x.BatchId != null);
			}
			if (single) await VerifySinglePunchAsync(gates[0] with { Staff = gates[0].School.Staff.Take(active + 1).ToArray() });

			async Task<List<Checkout>> MeasureAsync(string label, int schools, int size, int rounds,
				bool paced = false, int lanes = 1, int spacingMs = 0, int periodMs = 2000)
			{
				var samples = new List<Checkout>();
				var commits = new ConcurrentQueue<double>();
				using var commands = new SqlCommandCount(transactionCommitsMs: commits);
				// Process counters moved backwards in adaptive server GC runs. Use a separate fixed-heap run for allocations.
				var measureAllocations = !GCSettings.IsServerGC || Environment.GetEnvironmentVariable("DOTNET_GCDynamicAdaptationMode") == "0";
				var allocated = measureAllocations ? GC.GetTotalAllocatedBytes(precise: true) : 0;
				var pause = GC.GetTotalPauseDuration();
				var start = Stopwatch.GetTimestamp();
				var retries = 0;
				// Each physical gate can send its next punch independently of slow schools.
				if (paced)
				{
					var workers = from gate in gates from lane in Enumerable.Range(0, lanes)
						select RunGateAsync(gate, lane);
					samples.AddRange((await Task.WhenAll(workers)).SelectMany(batch => batch));
					offset += rounds * lanes;
				}
				else
				{
					for (var round = 0; round < rounds; round++)
					{
						foreach (var cohort in gates.Chunk(schools))
						{
							var release = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
							var requests = (from gate in cohort from lane in Enumerable.Range(0, lanes)
								select DispatchAsync(gate, lane)).ToArray();
							release.SetResult(Stopwatch.GetTimestamp());
							samples.AddRange(await Task.WhenAll(requests));

							async Task<Checkout> DispatchAsync(Gate gate, int lane)
							{
								var wave = await release.Task;
								var lag = await WaitUntilAsync(wave, lane * spacingMs);
								var before = GC.GetTotalPauseDuration();
								var result = await SendPunchesAsync(gate, gate.Host(lane), offset + lane * size, size, lag: lag);
								return result with { OverlappingPauseMs = (GC.GetTotalPauseDuration() - before).TotalMilliseconds };
							}
						}
						offset += lanes * size;
					}
				}

				async Task<Checkout[]> RunGateAsync(Gate gate, int lane)
				{
					var results = new Checkout[rounds];
					for (var round = 0; round < rounds; round++)
					{
						var due = round * periodMs + (lane * schools + gate.Index) * (periodMs / Math.Max(2, lanes)) / schools;
						var lag = await WaitUntilAsync(start, due);
						var staffIndex = offset + round * lanes + lane;
						var sent = Stopwatch.GetTimestamp();
						var before = GC.GetTotalPauseDuration();
						var result = await SendPunchesAsync(gate, gate.Host(lane), staffIndex, 1, lag: lag);
						for (var retry = 0; result.RetryAfter is { } delay && retry < 3; retry++)
						{
							System.Threading.Interlocked.Increment(ref retries);
							await Task.Delay(delay * (1 << retry) + TimeSpan.FromMilliseconds(gate.Index * 3));
							result = await SendPunchesAsync(gate, gate.Host(lane + retry + 1), staffIndex, 1, lag: lag);
						}
						results[round] = result with
						{
							Ms = Stopwatch.GetElapsedTime(sent).TotalMilliseconds,
							OverlappingPauseMs = (GC.GetTotalPauseDuration() - before).TotalMilliseconds
						};
					}
					return results;
				}

				static async Task<double> WaitUntilAsync(long clock, int due)
				{
					var delay = due - Stopwatch.GetElapsedTime(clock).TotalMilliseconds;
					if (delay > 0) await Task.Delay(TimeSpan.FromMilliseconds(delay));
					return Math.Max(0, Stopwatch.GetElapsedTime(clock).TotalMilliseconds - due);
				}

				var elapsed = Stopwatch.GetElapsedTime(start);
				var paused = GC.GetTotalPauseDuration() - pause;
				var bytes = measureAllocations ? GC.GetTotalAllocatedBytes(precise: true) - allocated : 0;
				var allocation = bytes > 0 ? $"{bytes / 1e6 / samples.Count:F2}" : "unavailable";
				var schoolLocks = commands.SchoolLockStatementMs.Order().ToArray();
				var commitTimes = commits.Order().ToArray();
				var overlaps = samples.Select(x => x.OverlappingPauseMs).Order().ToArray();
				var errors = samples.Where(x => x.Error != null).ToArray();
				var times = samples.Select(x => x.Ms).Order().ToArray();
				var total = samples.Select(x => x.Ms + x.Lag).Order().ToArray();
				var schoolP95 = samples.GroupBy(x => x.School).Select(g => Quantile(g.Select(x => x.Ms).Order().ToArray(), .95)).ToArray();
				var rate = (samples.Count - errors.Length) * size / elapsed.TotalSeconds;
				output.WriteLine($"{label} schools={schools} lanes={lanes} spacingMs={spacingMs} size={size} rounds={rounds} n={times.Length} " +
					$"errors={errors.Length} retries={retries} timeouts={errors.Count(x => x.Error == "timeout")} punches/s={rate:F1} " +
					$"p50={Quantile(times, .5):F1} p95={Quantile(times, .95):F1} p99={Quantile(times, .99):F1} ms " +
					$"school p95 range={schoolP95.Min():F1}-{schoolP95.Max():F1} ms scheduled p95={Quantile(total, .95):F1} ms max dispatch lag={samples.Max(x => x.Lag):F1} ms " +
					$"SQL/request={(double)commands.Count / times.Length:F1} shift locks={commands.ShiftLocks} " +
					$"allocated MB/request={allocation} GC pause={paused.TotalMilliseconds:F1}/{elapsed.TotalMilliseconds:F1} ms " +
					$"GC overlap p95={Quantile(overlaps, .95):F1} ms school lock statements={schoolLocks.Length} " +
					$"statement p95={Quantile(schoolLocks, .95):F1} ms max={Quantile(schoolLocks, 1):F1} ms " +
					$"commits={commitTimes.Length} commit p95={Quantile(commitTimes, .95):F1} ms max={Quantile(commitTimes, 1):F1} ms");
				errors.ShouldBeEmpty(string.Join(", ", errors.Take(5).Select(x => $"school {x.School} {x.Error}")));
				return samples;

				static double Quantile(double[] values, double q) =>
					values.Length == 0 ? double.NaN : values[(int)Math.Ceiling(values.Length * q) - 1];
			}
		}

		private static async Task<Checkout> SendPunchesAsync(Gate gate, HttpClient client, int offset, int count,
			bool arrival = false, double lag = 0)
		{
			var direction = arrival ? "in" : "out";
			var ids = gate.Staff.Skip(offset).Take(count).ToArray();
			ids.Length.ShouldBe(count);
			var events = ids.Select((id, i) => Punch(id, direction, arrival ? "09:00" : "17:00", $"{direction}-{offset + i}")).ToArray();
			var start = Stopwatch.GetTimestamp();
			try
			{
				using var response = await client.PostAsJsonAsync(AttendanceDeviceEventApi_Tests.Route,
					new { integrationProvider = "Gate", events }, JsonOptions);
				var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
				if (response.StatusCode != HttpStatusCode.OK)
					return new(gate.Index, ms, lag, $"HTTP {(int)response.StatusCode}", [],
						response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable
							? response.Headers.RetryAfter?.Delta : null);
				var rows = await response.Content.ReadFromJsonAsync<AttendanceDeviceEventDto[]>(JsonOptions);
				if (rows == null || rows.Length != count || rows.Where((row, i) =>
					row.EmployeeId != ids[i] || row.Id == null || row.ExternalEventId != $"{direction}-{offset + i}" ||
					row.Status != (arrival ? "pending" : "applied") || row.BatchId.HasValue == arrival).Any())
					return new(gate.Index, ms, lag, "invalid receipt", []);
				return new(gate.Index, ms, lag, null, rows);
			}
			catch (OperationCanceledException) { return new(gate.Index, Stopwatch.GetElapsedTime(start).TotalMilliseconds, lag, "timeout", []); }
			catch (HttpRequestException e) { return new(gate.Index, Stopwatch.GetElapsedTime(start).TotalMilliseconds, lag, e.Message, []); }
		}
	}
}
