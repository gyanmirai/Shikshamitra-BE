using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceDeviceEventApi_Tests;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterPostgresCapacity_Tests
{
	[PayrollPostgresFact]
	public async Task Concurrent_school_device_bursts_preserve_receipts_and_bound_sql()
	{
		using var first = new PayrollPostgresTestFactory();
		using var second = new AttachedFactory();
		await new Scenario(first, output).DeviceBurstAsync(second);
	}

	private sealed partial class Scenario
	{
		private static void ConfigureDevicePolicies(ShikshaMitraDbContext db, AcademicYear year,
			AttendanceCaptureMode mode = AttendanceCaptureMode.Integrated, bool exportCalendar = false)
		{
			var calendar = HrStarterPolicyDefaults.Calendar(Guid.NewGuid(), year);
			if (exportCalendar)
				calendar.Update(calendar.Name, calendar.Status, year.StartDate, year.EndDate,
					AttendanceWeeklyOffPattern.Custom, [5, 6], calendar.HolidaySyncMode);
			db.AddRange(calendar, HrStarterPolicyDefaults.Payroll(Guid.NewGuid(), year, calendar.Id),
				HrStarterPolicyDefaults.Leave(Guid.NewGuid(), year, Guid.NewGuid(), Guid.NewGuid()),
				new AttendancePolicy(Guid.NewGuid(), year.TenantId, year.Id, calendar.Id, "Gate", HrPolicyStatus.Active,
					true, mode, 75, 50, 0, AttendanceMissingPunchBehavior.RequiresReview,
					true, 5, 0, AttendancePenaltyType.DeductFullDay, 2, false, 0, false, null, null,
					AttendanceHolidayWorkBehavior.NoBenefit, false));
		}

		internal async Task DeviceBurstAsync(ShikshaMitraApiTestFactory peer)
		{
			using var a = Factory.CreateClient();
			using var b = peer.CreateClient();
			var rounds = Environment.GetEnvironmentVariable("HR_ATTENDANCE_DEVICE_SUSTAINED") == "1" ? 100 : 10;
			var burstOffset = 1 + rounds * 5;
			var east = await CreateSchoolAsync(a, "East", Date, burstOffset + 50);
			var west = await CreateSchoolAsync(b, "West", Date, burstOffset + 50);
			using var eastPeer = peer.CreateClient();
			foreach (var header in new[] { TestAuthHandler.TestTenantIdHeader, TestAuthHandler.TestUserIdHeader })
				eastPeer.DefaultRequestHeaders.Add(header, a.DefaultRequestHeaders.GetValues(header));

			async Task<(AttendanceDeviceEventDto[] Rows, double Ms)> Submit(
				School school, int offset, int count, bool departure, HttpClient? client = null)
			{
				var ids = school.Staff.Skip(offset).Take(count).ToArray();
				var direction = departure ? "out" : "in";
				var events = ids.Select((id, i) => Punch(id, direction, departure ? "17:00" : "09:00",
					$"{direction}-{offset + i}")).ToArray();
				var started = Stopwatch.GetTimestamp();
				using var response = await (client ?? school.Client).PostAsJsonAsync(
					AttendanceDeviceEventApi_Tests.Route, new { integrationProvider = "Gate", events }, JsonOptions);
				var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
				if (offset == 0)
					output.WriteLine($"{school.Name} departure={departure} first={elapsed:F1}ms db={Timing(response, "db"):F1}ms db-open={Timing(response, "db-open"):F1}ms");
				response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
				var rows = (await response.Content.ReadFromJsonAsync<AttendanceDeviceEventDto[]>(JsonOptions))!;
				rows.Select(row => row.EmployeeId!.Value).ShouldBe(ids);
				foreach (var row in rows)
					row.Status.ShouldBe(departure ? "applied" : "pending", row.ErrorCode);
				return (rows, elapsed);
			}

			foreach (var departure in new[] { false, true })
			{
				var cold = await Task.WhenAll(Submit(east, 0, 1, departure), Submit(west, 0, 1, departure));
				output.WriteLine($"Device cold departure={departure} max={cold.Max(r => r.Ms):F1}ms");
				var samples = new List<double>();
				using var commands = new SqlCommandCount();
				for (var offset = 1; offset < burstOffset; offset += 5)
				{
					var responses = await Task.WhenAll(Submit(east, offset, 5, departure), Submit(west, offset, 5, departure));
					samples.AddRange(responses.Select(r => r.Ms));
				}
				samples.Sort();
				double Quantile(double q) => samples[(int)Math.Ceiling(samples.Count * q) - 1];
				output.WriteLine($"Device departure={departure} n={samples.Count} size=5 concurrency=2 p50={Quantile(.5):F1} p95={Quantile(.95):F1} p99={Quantile(.99):F1} ms SQL={commands.Count}");
				// Leave room for incidental host reads, but catch a return to full hierarchy resolution.
				commands.Count.ShouldBeLessThan((departure ? 44 : 13) * samples.Count);

				var before = commands.Count;
				var locks = commands.ShiftLocks;
				var burst = await Task.WhenAll(Submit(east, burstOffset, 50, departure), Submit(west, burstOffset, 50, departure),
					Submit(east, burstOffset, 50, departure, eastPeer));
				output.WriteLine($"Device burst departure={departure} size=50 concurrency=3 max={burst.Max(r => r.Ms):F1}ms SQL={commands.Count - before} shiftLocks={commands.ShiftLocks - locks}");
				burst[0].Rows.Select(x => x.Id).ShouldBe(burst[2].Rows.Select(x => x.Id));
				burst[0].Rows.Select(x => x.BatchId).ShouldBe(burst[2].Rows.Select(x => x.BatchId));
				burst[0].Rows.Select(x => x.Id).Intersect(burst[1].Rows.Select(x => x.Id)).ShouldBeEmpty();
				if (!departure) continue;
				(commands.ShiftLocks - locks).ShouldBe(2);
				(commands.Count - before).ShouldBeLessThan(120);
				foreach (var response in burst)
					response.Rows.Select(row => row.BatchId).Distinct().Count().ShouldBe(1);
			}
			await VerifyExcessPunchesAsync(east, west);
			foreach (var school in new[] { east, west })
			{
				var result = await school.Client.GetFromJsonAsync<PagedResultDto<AttendanceDeviceEventDto>>(
					$"{AttendanceDeviceEventApi_Tests.Route}?status=applied&maxResultCount=100", JsonOptions);
				result!.TotalCount.ShouldBe(2 * school.Staff.Count);
				result.Items.ShouldAllBe(x => school.Staff.Contains(x.EmployeeId!.Value) && x.BatchId != null);
				var tenant = Guid.Parse(school.Client.DefaultRequestHeaders.GetValues(TestAuthHandler.TestTenantIdHeader).Single());
				await AssertTimetableMatchesAsync(Date, school.Staff.ToArray(), tenant);
			}
			await VerifyInterleavedDaysAsync(east);
			await VerifyOverlappingManualYearAsync(east);
		}

		private async Task VerifyExcessPunchesAsync(params School[] schools)
		{
			using var commands = new SqlCommandCount();
			var start = Stopwatch.GetTimestamp();
			await Task.WhenAll(schools.Select(async school =>
			{
				var events = school.Staff.Take(50).Select((id, i) => Punch(id, "out", "18:00", $"extra-{i}"));
				using var response = await school.Client.PostAsJsonAsync(AttendanceDeviceEventApi_Tests.Route,
					new { integrationProvider = "Gate", events }, JsonOptions);
				response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
				var rows = (await response.Content.ReadFromJsonAsync<AttendanceDeviceEventDto[]>(JsonOptions))!;
				rows.Select(x => x.EmployeeId!.Value).ShouldBe(school.Staff.Take(50));
				rows.ShouldAllBe(x => x.ErrorCode == HRErrorCodes.AttendanceDeviceExistingMark &&
					x.Status == "failed" && !x.CanRetry && x.BatchId == null);
			}));
			output.WriteLine($"Device excess size=50 concurrency=2 elapsed={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1}ms SQL={commands.Count}");
			commands.Count.ShouldBeLessThan(500);
		}

		private async Task VerifyOverlappingManualYearAsync(School school)
		{
			var tenant = Guid.Parse(school.Client.DefaultRequestHeaders.GetValues(TestAuthHandler.TestTenantIdHeader).Single());
			var later = Date.AddDays(21);
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using (services.GetRequiredService<ICurrentTenant>().Change(tenant))
			using (var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true))
			{
				var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				var values = db.Entry(await db.Set<AcademicYear>().SingleAsync()).CurrentValues.Clone();
				values[nameof(AcademicYear.Id)] = Guid.NewGuid();
				values[nameof(AcademicYear.Name)] = "Later term";
				values[nameof(AcademicYear.StartDate)] = later.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
				var year = (AcademicYear)values.ToObject();
				db.Add(year);
				ConfigureDevicePolicies(db, year, AttendanceCaptureMode.ManualStatus);
				await unit.CompleteAsync();
			}
			var events = new[] { "in", "out" }.Select(direction => new
			{
				employeeId = school.Employee, direction, externalEventId = $"later-{direction}",
				occurredAt = $"{later:yyyy-MM-dd}T{(direction == "in" ? "09:00" : "17:00")}:00+05:30"
			});
			using var response = await school.Client.PostAsJsonAsync(AttendanceDeviceEventApi_Tests.Route,
				new { integrationProvider = "Gate", events }, JsonOptions);
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			var rows = (await response.Content.ReadFromJsonAsync<AttendanceDeviceEventDto[]>(JsonOptions))!;
			rows.Length.ShouldBe(2);
			rows.ShouldAllBe(row => row.ErrorCode == HRErrorCodes.AttendanceDevicePolicyRequired && row.BatchId == null);
		}

		private async Task VerifyInterleavedDaysAsync(School school)
		{
			var staff = school.Staff.Take(2).ToArray();
			var events = new[] { (Staff: 0, Days: 14), (Staff: 1, Days: 7), (Staff: 1, Days: 14) }
				.SelectMany(pair => new[] { "in", "out" }.Select(direction => new
				{
					employeeId = staff[pair.Staff], direction,
					externalEventId = $"late-{pair.Staff}-{pair.Days}-{direction}",
					occurredAt = $"{Date.AddDays(pair.Days):yyyy-MM-dd}T{(direction == "in" ? "09:10" : "17:00")}:00+05:30"
				})).ToArray();
			using var response = await school.Client.PostAsJsonAsync(AttendanceDeviceEventApi_Tests.Route,
				new { integrationProvider = "Gate", events }, JsonOptions);
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			var rows = (await response.Content.ReadFromJsonAsync<AttendanceDeviceEventDto[]>(JsonOptions))!;
			rows.Select(x => x.ExternalEventId).ShouldBe(events.Select(x => x.externalEventId));
			rows.ShouldAllBe(x => x.Status == "applied");

			// The day-14 receipt itself must reflect the second late arrival, before any later reconciliation.
			using var scope = Factory.Services.CreateScope();
			var tenant = Guid.Parse(school.Client.DefaultRequestHeaders.GetValues(TestAuthHandler.TestTenantIdHeader).Single());
			using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var batch = rows[4].BatchId!.Value;
			var imports = await scope.ServiceProvider.GetRequiredService<IRepository<AttendanceImportRow, Guid>>()
				.GetListAsync(row => row.BatchId == batch);
			imports.Single(x => x.AcceptedEmployeeId == staff[1]).Status.ShouldBe(nameof(EmployeeAttendanceStatusType.FullDayLeave));
			imports.Single(x => x.AcceptedEmployeeId == staff[0]).Status.ShouldBe(nameof(EmployeeAttendanceStatusType.Present));
			await unit.CompleteAsync();
		}
	}
}
