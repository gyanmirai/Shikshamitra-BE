using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Dashboard;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterPostgresCapacity_Tests
{
	private const string OverviewsVariable = "HR_DASHBOARD_OVERVIEWS_TEST_POSTGRES";
	/// <summary>The register's payroll rule for one policy and month, read only when payroll works a day that attendance has off.</summary>
	private const int PayrollCalendarCommands = 16;
	private static readonly int OverviewStaff =
		int.TryParse(Environment.GetEnvironmentVariable("HR_DASHBOARD_OVERVIEWS_STAFF"), out var count) ? count : 500;

	[AttendanceRegisterCapacityPostgresFact(OverviewsVariable)]
	public async Task Dashboard_overviews_should_use_a_fixed_number_of_commands()
	{
		using var factory = new AttendanceRegisterCapacityPostgresFactory(OverviewsVariable);
		await new Scenario(factory, output).MeasureOverviewsAsync();
	}

	private sealed partial class Scenario
	{
		public async Task MeasureOverviewsAsync()
		{
			var date = SeededAttendanceCalendar.WorkingDay;
			var month = EmployeeTestHelper.SchoolToday.ToString("yyyy-MM", CultureInfo.InvariantCulture);
			var (_, staff) = await SeedAsync(OverviewStaff, start: date.AddDays(-4), punchOffsets: [0, 1, 2, 3, 4]);
			// A new staff scope makes earlier calculations out of date, so the administrator comes first.
			using var client = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
			await SeedOverviewsAsync(staff, month);
			(string Name, string Url, int MostCommands)[] routes =
			[
				("HR overview", "/api/hr/dashboard/overview", 24),
				("HR overview, marked week", $"/api/hr/dashboard/overview?date={date:yyyy-MM-dd}", 24),
				("Attendance", $"/api/hr/dashboard/attendance?date={date:yyyy-MM-dd}", 13),
				("Payroll overview", $"/api/payroll/run/overview?month={month}", 10),
				("Leave team overview", "/api/leave-management/team-overview", 10),
			];
			using var commands = new SqlCommandCount();
			foreach (var (name, url, mostCommands) in routes) await MeasureAsync(name, url, mostCommands);
			commands.FullPunchReads.ShouldBe(0);
			var register = await client.GetFromJsonAsync<RunPayrollResponse>($"/api/payroll/run/register?month={month}&pageSize=1", JsonOptions);
			register!.IsCurrent.ShouldBeTrue("The payroll reads must include a current calculation.");
			await CheckTimesAsync(client, month);

			// Everyone's marked Saturday is off in the attendance calendar. It stops needing a review once payroll schedules it.
			var saturday = date.AddDays(-4);
			(await ReadSaturdayAsync()).NeedsReview.ShouldBeGreaterThanOrEqualTo(OverviewStaff);
			await ScheduleSaturdaysInPayrollAsync(date);
			(await ReadSaturdayAsync()).NeedsReview.ShouldBeLessThan(OverviewStaff);
			await MeasureAsync("HR overview, other payroll calendar", $"/api/hr/dashboard/overview?date={date:yyyy-MM-dd}", 24 + PayrollCalendarCommands);
			await MeasureAsync("Attendance, other payroll calendar", $"/api/hr/dashboard/attendance?date={date:yyyy-MM-dd}", 13 + PayrollCalendarCommands);

			async Task<HRDashboardDailyCountsDto> ReadSaturdayAsync() =>
				(await client.GetFromJsonAsync<HRAttendanceDashboardDto>($"/api/hr/dashboard/attendance?date={date:yyyy-MM-dd}", JsonOptions))!
					.Trend.Single(day => day.Date == $"{saturday:yyyy-MM-dd}");

			async Task MeasureAsync(string name, string url, int mostCommands)
			{
				var before = commands.Count;
				var (first, bytes) = await SampleAsync(url);
				var firstCommands = commands.Count - before;
				for (var i = 0; i < 5; i++) await SampleAsync(url);
				before = commands.Count;
				await SampleAsync(url);
				var warmCommands = commands.Count - before;
				var times = new double[Samples * 4];
				for (var i = 0; i < Samples; i++)
					(await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SampleAsync(url)))).Select(x => x.Elapsed).ToArray().CopyTo(times, i * 4);
				Array.Sort(times);
				double Quantile(double fraction) => times[(int)Math.Ceiling(times.Length * fraction) - 1];
				output.WriteLine($"{name}, {OverviewStaff} staff, first {first:F0} ms ({firstCommands} commands), warm {warmCommands} commands, " +
					$"{bytes} bytes, 4 readers, warm n={times.Length}, p50 {Quantile(.50):F0} ms, p95 {Quantile(.95):F0} ms, p99 {Quantile(.99):F0} ms, errors 0.");
				warmCommands.ShouldBeLessThanOrEqualTo(mostCommands, name);
			}

			async Task<(double Elapsed, int Bytes)> SampleAsync(string url)
			{
				var start = Stopwatch.GetTimestamp();
				using var response = await client.GetAsync(url);
				var body = await response.Content.ReadAsByteArrayAsync();
				var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
				response.EnsureSuccessStatusCode();
				return (elapsed, body.Length);
			}
		}

		/// <summary>Moves the school's default payroll policy to a calendar that has only Sunday off.</summary>
		private Task ScheduleSaturdaysInPayrollAsync(DateOnly date) => WriteAsync(async (_, db) =>
		{
			var day = date.ToDateTime(TimeOnly.MinValue);
			var year = await db.Set<AcademicYear>().SingleAsync(x => x.StartDate <= day && x.EndDate >= day);
			var calendar = new WorkCalendarPolicy(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId), year.Id, "Payroll with Saturdays",
				HrPolicyStatus.Active, year.StartDate, year.EndDate, AttendanceWeeklyOffPattern.Sunday, [], WorkCalendarHolidaySyncMode.LinkedWithOverrides);
			db.Add(calendar);
			await db.SaveChangesAsync();
			(await db.Set<PayrollPolicy>().Where(x => x.AcademicYearId == year.Id && x.IsDefault)
				.ExecuteUpdateAsync(row => row.SetProperty(x => x.WorkCalendarPolicyId, calendar.Id))).ShouldBe(1);
		});

		/// <summary>Stored instants must read the same whatever time zone the server runs in.</summary>
		private static async Task CheckTimesAsync(HttpClient client, string month)
		{
			var payroll = (await client.GetFromJsonAsync<PayrollOverviewDto>($"/api/payroll/run/overview?month={month}", JsonOptions))!;
			payroll.Cycle!.LastCalculatedAt!.Value.ShouldBe(DateTimeOffset.UtcNow, TimeSpan.FromHours(1));
			var team = (await client.GetFromJsonAsync<LeaveTeamOverviewDto>("/api/leave-management/team-overview", JsonOptions))!;
			team.OldestPendingDays.ShouldBe(0);
		}

		/// <summary>Six months of payslips, a completed run for this month and 80 leave requests around today.</summary>
		private async Task SeedOverviewsAsync(Guid[] staff, string month)
		{
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			var actor = Guid.Parse(TestAuthHandler.TestUserId);
			var policy = await CreateOverviewLeavePolicyAsync();
			await WriteAsync(async (_, db) =>
			{
				string[] departments = ["Science", "Arts", "Sports", "Transport", "Office"];
				for (var i = 0; i < departments.Length; i++)
				{
					var members = staff.Where((_, index) => index % 6 == i).ToArray();
					var name = departments[i];
					await db.Set<Employee>().Where(x => members.Contains(x.Id))
						.ExecuteUpdateAsync(row => row.SetProperty(x => x.Department, name));
				}
			});
			var thisMonth = DateOnly.ParseExact($"{month}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
			for (var offset = 0; offset < 6; offset++)
			{
				var paidMonth = thisMonth.AddMonths(-offset).ToString("yyyy-MM", CultureInfo.InvariantCulture);
				await WriteAsync((_, db) =>
				{
					db.AddRange(staff.Take(offset == 0 ? staff.Length / 5 : staff.Length).Select((id, index) =>
					{
						var slip = CreateSlip(tenantId, id, paidMonth);
						slip.FinalizeSlip();
						if (offset > 0 || index % 2 == 0) slip.RecordPayment(DateTimeOffset.UtcNow, "TEST-PAYMENT", actor, Guid.NewGuid());
						return slip;
					}));
					return Task.CompletedTask;
				});
			}
			await WriteAsync((_, db) =>
			{
				var today = EmployeeTestHelper.SchoolToday;
				db.AddRange(staff.Take(80).Select((id, index) =>
				{
					var from = new DateTimeOffset(today.AddDays(index % 20).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
					var leave = EmployeeLeave.Create(Guid.NewGuid(), tenantId, id, policy.Id, policy.Rules.Single(x => x.PaidType == "Unpaid").Id,
						LeavePaidType.Unpaid, from, from.AddDays(index % 3), "Synthetic leave");
					if (index % 2 == 0)
						typeof(EmployeeLeave).GetProperty(nameof(EmployeeLeave.Status))!.SetValue(leave, EmployeeLeaveStatusType.Approved);
					return leave;
				}));
				return Task.CompletedTask;
			});
			// Saved last, because a leave change makes an earlier calculation out of date.
			await WriteAsync(async (services, db) =>
			{
				// The run covers the few staff added by the factory as well, so it matches the administrator's payroll scope.
				var covered = await PayrollScopedEmployeeResolver.ReadEligibleIdsAsync(db.Set<Employee>().AsNoTracking(),
					thisMonth.Year, thisMonth.Month, services.GetRequiredService<IAsyncQueryableExecuter>());
				// The calculation job stamps runs with the application clock, not with UTC.
				var now = services.GetRequiredService<IClock>().Now;
				var run = new PayrollPreviewRun(Guid.NewGuid(), tenantId, actor, month, null,
					PayrollPreviewRunAppService.ScopeFingerprint(covered), covered.Count, now);
				run.Start(await services.GetRequiredService<IPayrollInputRevisionStore>().ReadMonthAsync(month), now);
				run.Complete("{}", now);
				db.Add(run);
				var random = new Random(7);
				var bytes = new byte[2_000];
				db.AddRange(covered.Select((id, index) =>
				{
					random.NextBytes(bytes);
					return new PayrollPreviewEmployee(Guid.NewGuid(), tenantId, run.Id, id, $"Capacity Staff {index:D4}", $"CAP{index:D4}",
						$$"""{"synthetic":"{{Convert.ToHexString(bytes)}}"}""", netPay: 15_000m,
						issueCodes: index % 10 == 9 ? [IssueCodes.NoAttendance] : []);
				}));
				db.AddRange(staff.Where((_, index) => index % 3 == 0)
					.Select(id => new PayrollRunReview(Guid.NewGuid(), tenantId, month, id, actor, DateTime.UtcNow, run.Id)));
			});
			// A bulk load leaves the planner without the statistics that a running database has.
			await WriteAsync((_, db) => db.Database.ExecuteSqlRawAsync("ANALYZE"));
		}

		private async Task<LeavePolicyResponse> CreateOverviewLeavePolicyAsync()
		{
			using var response = await Client.PostAsJsonAsync($"/api/leave-policies?academicYearId={await Factory.ReadCurrentAcademicYearIdAsync()}",
				new LeavePolicyCreateRequest
				{
					PolicyTitle = $"Overviews {Guid.NewGuid():N}", Status = "Active", Description = "Synthetic leave policy",
					EffectiveFrom = EmployeeTestHelper.SchoolToday.ToDateTime(TimeOnly.MinValue),
					Rules =
					[
						new() { PaidType = "Paid", EntitlementMode = "Limited", AccrualPolicyType = "Yearly", LeaveCount = 12, RequiresApproval = true },
						new() { PaidType = "Unpaid", EntitlementMode = "Unlimited", AccrualPolicyType = "Yearly",
							RequiresApproval = true, AllowNegativeBalance = true }
					]
				}, JsonOptions);
			response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
			return (await response.Content.ReadFromJsonAsync<LeavePolicyResponse>(JsonOptions))!;
		}

		private async Task WriteAsync(Func<IServiceProvider, ShikshaMitraDbContext, Task> write)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await write(services, await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync());
			await unit.CompleteAsync();
		}

		private static SalarySlip CreateSlip(Guid tenantId, Guid employeeId, string month) => (SalarySlip)Activator.CreateInstance(
			typeof(SalarySlip), BindingFlags.Instance | BindingFlags.NonPublic, null,
			[Guid.NewGuid(), (Guid?)tenantId, employeeId, month, new List<SalarySlipLineItem> { new("Basic", 15_000m) },
				new List<SalarySlipLineItem>(), DateTime.UtcNow, null], null)!;
	}
}
