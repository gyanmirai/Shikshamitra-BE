using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceRegisterPostgresCapacity_Tests(ITestOutputHelper output)
{
	[AttendanceRegisterCapacityPostgresFact]
	public async Task Measures_both_grouped_register_routes_at_normal_and_maximum_page_size()
	{
		using var factory = new AttendanceRegisterCapacityPostgresFactory();
		await new Scenario(factory, output).RunAsync();
	}

	private sealed class Scenario(AttendanceRegisterCapacityPostgresFactory factory, ITestOutputHelper output) : ShikshaMitraApiTestBase(factory)
	{
		private const string StaffPrefix = "Capacity Staff";
		private const int StaffCount = 500;
		private const int DateCount = 367;
		private const int Samples = 20;

		public async Task RunAsync()
		{
			await EnsureDefaultTestUserHasTenantWideScopeAsync();
			var first = await SeedAsync();
			using var commands = new SqlCommandCount();
			output.WriteLine($"Local in-process HTTP client, WSL PostgreSQL on loopback, one concurrent request, {StaffCount} staff, {first:yyyy-MM-dd} to {first.AddDays(DateCount - 1):yyyy-MM-dd}, eight accepted punch days per staff member.");
			foreach (var (dayCount, size) in new[] { (31, 50), (DateCount, 50), (DateCount, StaffCount) })
			{
				var last = first.AddDays(dayCount - 1);
				await MeasureAsync("direct grouped register", dayCount, size, () => Client.GetAsync(
					$"/api/hr/attendance/register/grouped?startDate={first:yyyy-MM-dd}&endDate={last:yyyy-MM-dd}&search={Uri.EscapeDataString(StaffPrefix)}&maxResultCount={size}&includeDays=false"));
				await MeasureAsync("generic filtered register", dayCount, size, () => Client.PostAsJsonAsync("/api/hr/table-query", new
				{
					table = "hr-attendance-register", offset = 0, size,
					query = new { startDate = first.ToString("yyyy-MM-dd"), endDate = last.ToString("yyyy-MM-dd"), includeDays = false },
					criteria = new { filters = new[] { new { column = "employeeName", type = "contains", value = StaffPrefix } } }
				}, JsonOptions));
			}

			var employeeId = (await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(
				$"/api/hr/attendance/register/grouped?startDate={first:yyyy-MM-dd}&endDate={first:yyyy-MM-dd}&search={Uri.EscapeDataString(StaffPrefix)}&maxResultCount=1&includeDays=false", JsonOptions))!.Items.Single().EmployeeId;
			await MeasureAsync("expanded employee days", DateCount, 1, () => Client.GetAsync(
				$"/api/hr/attendance/register/grouped?startDate={first:yyyy-MM-dd}&endDate={first.AddDays(DateCount - 1):yyyy-MM-dd}&employeeId={employeeId}&maxResultCount=1"), includeDays: true);

			async Task MeasureAsync(string route, int dayCount, int size, Func<Task<HttpResponseMessage>> send, bool includeDays = false)
			{
				var cold = await SampleAsync(checkPayload: true);
				var warm = new List<(double Milliseconds, int Queries)>(Samples);
				for (var index = 0; index < Samples; index++)
					warm.Add(await SampleAsync(checkPayload: false));
				var milliseconds = warm.Select(sample => sample.Milliseconds).Order().ToArray();
				output.WriteLine($"{route}, {dayCount} days, page {size}, first request {cold.Milliseconds:F0} ms ({cold.Queries} commands), warm n={Samples}, p50 {Quantile(.50):F0} ms, p95 {Quantile(.95):F0} ms, p99 {Quantile(.99):F0} ms, commands {warm.Min(x => x.Queries)}-{warm.Max(x => x.Queries)}, errors 0.");
				double Quantile(double fraction) => milliseconds[(int)Math.Ceiling(milliseconds.Length * fraction) - 1];

				async Task<(double Milliseconds, int Queries)> SampleAsync(bool checkPayload)
				{
					var before = commands.Count;
					var start = Stopwatch.GetTimestamp();
					using var response = await send();
					var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
					var queries = commands.Count - before;
					response.EnsureSuccessStatusCode();
					if (checkPayload)
					{
						var body = await response.Content.ReadAsStreamAsync();
						if (body.CanSeek)
							output.WriteLine($"{route}, {dayCount} days, page {size}, response bytes {body.Length}.");
						var page = (await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions))!;
						page.TotalCount.ShouldBe(includeDays ? 1 : StaffCount);
						page.Items.Count.ShouldBe(size);
						page.Items.ShouldAllBe(row => row.Days.Count == (includeDays ? dayCount : 0));
						var marked = dayCount == DateCount ? 8 : 2;
						page.Items.ShouldAllBe(row => row.RecordedDays == dayCount && row.Present == marked);
						if (route == "generic filtered register")
						{
							// Table criteria narrow rows, while summary totals retain the authorized register scope.
							var full = await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(
								$"/api/hr/attendance/register/grouped?startDate={first:yyyy-MM-dd}&endDate={first.AddDays(dayCount - 1):yyyy-MM-dd}&maxResultCount=1&includeDays=false", JsonOptions);
							page.Summary.Present.ShouldBe(full!.Summary.Present);
							page.Summary.NotMarked.ShouldBe(full.Summary.NotMarked);
							page.Summary.StaffCount.ShouldBe(full.Summary.StaffCount);
						}
						else
						{
							page.Summary.Present.ShouldBe(marked * page.TotalCount);
							page.Summary.NotMarked.ShouldBe((dayCount - marked) * page.TotalCount);
						}
						if (includeDays) page.Items.SelectMany(row => row.Days).ShouldContain(day => day.Timing != null);
					}
					return (elapsed, queries);
				}
			}
		}

		private async Task<DateOnly> SeedAsync()
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(Factory.SeededAcademicYearId);
			var first = DateOnly.FromDateTime(year.StartDate);
			var shift = await services.GetRequiredService<IRepository<EmployeeWorkShift, Guid>>().GetAsync(Factory.SeededShiftId);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var template = await db.Set<Employee>().AsNoTracking().FirstAsync(employee => employee.TenantId == tenantId);
			var employees = Enumerable.Range(0, StaffCount).Select(index =>
			{
				var values = db.Entry(template).CurrentValues.Clone();
				values[nameof(Employee.Id)] = Guid.NewGuid();
				values[nameof(Employee.UserId)] = null;
				values[nameof(Employee.EmployeeCode)] = $"CAP{index:D4}";
				values[nameof(Employee.FirstName)] = "Capacity";
				values[nameof(Employee.MiddleName)] = null;
				values[nameof(Employee.LastName)] = $"Staff {index:D4}";
				values[nameof(Employee.PanNo)] = $"CAPAA{index:D4}A";
				values[nameof(Employee.AdharNo)] = index.ToString("D12");
				values[nameof(Employee.EmployeeStatusType)] = EmployeeStatusType.Active;
				values[nameof(Employee.DateOfJoining)] = first;
				values[nameof(Employee.StatusEffectiveDate)] = null;
				return (Employee)values.ToObject();
			}).ToArray();
			await services.GetRequiredService<IRepository<Employee, Guid>>().InsertManyAsync(employees);
			await services.GetRequiredService<IRepository<EmployeeShiftAssignment, Guid>>().InsertManyAsync(employees.Select(employee =>
				new EmployeeShiftAssignment(Guid.NewGuid(), employee.Id, shift, first)));
			var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
			await services.GetRequiredService<IRepository<EmployeeAttendance, Guid>>().InsertManyAsync(employees.SelectMany(employee =>
				Enumerable.Range(0, 8).Select(index =>
				{
					var date = first.AddDays(1 + index * 28);
					var arrival = shift.StartTime.AddMinutes(5);
					var departure = shift.EndTime;
					return new EmployeeAttendance
					{
						TenantId = tenantId, EmployeeId = employee.Id, AttendanceDate = date,
						StatusType = EmployeeAttendanceStatusType.Present, AcceptedSchoolTimeZoneId = zone.Id,
						CanonicalPunchAdopted = true, SchoolLocalTimeIn = arrival, SchoolLocalTimeOut = departure,
						TimeIn = new DateTimeOffset(date.ToDateTime(arrival), TimeSpan.Zero),
						TimeOut = new DateTimeOffset(date.ToDateTime(departure), TimeSpan.Zero),
						ResolvedPunchInUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(arrival), zone)),
						ResolvedPunchOutUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(departure), zone)),
					};
				})));
			await unit.CompleteAsync();
			return first;
		}
	}

	private sealed class SqlCommandCount : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
	{
		private readonly IDisposable all;
		private readonly List<IDisposable> subscriptions = [];
		private int count;
		public int Count => Volatile.Read(ref count);

		public SqlCommandCount() => all = DiagnosticListener.AllListeners.Subscribe(this);

		public void OnNext(DiagnosticListener listener)
		{
			if (listener.Name == "Microsoft.EntityFrameworkCore")
				subscriptions.Add(listener.Subscribe(this));
		}

		public void OnNext(KeyValuePair<string, object?> value)
		{
			if (value.Key == RelationalEventId.CommandExecuted.Name)
				Interlocked.Increment(ref count);
		}

		public void OnCompleted() { }
		public void OnError(Exception error) { }
		public void Dispose()
		{
			all.Dispose();
			foreach (var subscription in subscriptions)
				subscription.Dispose();
		}
	}
}


public sealed class AttendanceRegisterCapacityPostgresFactAttribute : FactAttribute
{
	public AttendanceRegisterCapacityPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AttendanceRegisterCapacityPostgresFactory.Variable)))
			Skip = "Set HR_ATTENDANCE_REGISTER_CAPACITY_TEST_POSTGRES to an empty, disposable loopback payroll_tests_* database.";
	}
}

internal sealed class AttendanceRegisterCapacityPostgresFactory : PayrollPostgresTestFactory
{
	internal const string Variable = "HR_ATTENDANCE_REGISTER_CAPACITY_TEST_POSTGRES";
	protected override string ConnectionVariable => Variable;
}
