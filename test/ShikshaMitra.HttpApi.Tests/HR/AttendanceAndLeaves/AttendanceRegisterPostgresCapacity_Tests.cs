using System;
using System.Collections.Concurrent;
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
using ShikshaMitra.Academic.Timetable.Substitutions;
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

public partial class AttendanceRegisterPostgresCapacity_Tests(ITestOutputHelper output)
{
	[AttendanceRegisterCapacityPostgresFact]
	public async Task Measures_both_grouped_register_routes_at_normal_and_maximum_page_size()
	{
		using var factory = new AttendanceRegisterCapacityPostgresFactory();
		await new Scenario(factory, output).RunAsync();
	}

	[AttendanceRegisterCapacityPostgresFact(AttendanceRegisterCapacityPostgresFactory.BulkVariable)]
	public async Task Bulk_attendance_reuses_staff_and_policy_reads_and_locks_the_shift_set_once()
	{
		using var factory = new AttendanceRegisterCapacityPostgresFactory(AttendanceRegisterCapacityPostgresFactory.BulkVariable);
		await new Scenario(factory, output).SaveBulkAsync();
	}

	private sealed partial class Scenario(PayrollPostgresTestFactory factory, ITestOutputHelper output, bool dense = false, bool exports = false) : ShikshaMitraApiTestBase(factory)
	{
		private const string StaffPrefix = "Capacity Staff";
		private const int StaffCount = 500;
		private const int DateCount = 367;
		private const int Samples = 20;
		private readonly int[] markedOffsets = dense || Environment.GetEnvironmentVariable("HR_ATTENDANCE_REGISTER_DENSE") == "1"
			? Enumerable.Range(0, (exports ? 40 : 44) * 7).Where(offset => offset % 7 < 5).ToArray()
			: Enumerable.Range(0, 8).Select(index => 1 + index * 28).ToArray();

		public async Task SaveBulkAsync()
		{
			await EnsureDefaultTestUserHasTenantWideScopeAsync();
			var date = SeededAttendanceCalendar.WorkingDay;
			var (_, employees) = await SeedAsync(100, start: date.AddDays(-28));
			using var commands = new SqlCommandCount();
			var start = Stopwatch.GetTimestamp();
			using var response = await Client.PostAsJsonAsync("/api/hr/attendance/take-attendance/day/save", new
			{
				attendanceDate = date.ToString("yyyy-MM-dd"),
				entries = employees.Select(employeeId => new { employeeId, statusWire = "PRESENT", inTime = "09:00", outTime = "17:00" })
			}, JsonOptions);
			output.WriteLine($"Bulk save n={employees.Length}: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms, {commands.Count} commands, {commands.ShiftLocks} employee lock commands, {commands.StaffReads} staff reads, {commands.PolicyReads} attendance policy reads, {commands.ShiftReads} shift reads, {commands.AvailabilityReads} timetable reads.");
			response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
			var saved = await response.Content.ReadFromJsonAsync<TakeAttendance.TakeAttendanceSaveOutput>(JsonOptions);
			saved!.UpsertedCount.ShouldBe(employees.Length);
			commands.ShiftLocks.ShouldBe(1);
			commands.StaffReads.ShouldBeInRange(1, 20);
			commands.PolicyReads.ShouldBeInRange(1, 10);
			commands.ShiftReads.ShouldBeInRange(1, 10);
			commands.AvailabilityReads.ShouldBe(1);
			await AssertTimetableMatchesAsync(date, employees);
		}

		private async Task AssertTimetableMatchesAsync(DateOnly date, Guid[] employees, Guid? tenantId = null)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId ?? Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var attendance = await services.GetRequiredService<IEmployeeAttendanceRepository>().GetListAsync(x =>
				x.AttendanceDate == date && Enumerable.Contains(employees, x.EmployeeId));
			attendance.Count.ShouldBe(employees.Length);
			var when = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			var availability = await services.GetRequiredService<IRepository<TeacherAvailability, Guid>>().GetListAsync(x =>
				x.AvailabilityDate == when && x.SourceType == TeacherAvailabilitySource.Attendance && !x.IsCancelled &&
				x.TeacherId.HasValue && Enumerable.Contains(employees, x.TeacherId.Value));
			var unavailable = attendance.Where(x => x.StatusType != EmployeeAttendanceStatusType.Present).ToList();
			availability.Count.ShouldBe(unavailable.Count);
			var byTeacher = availability.ToDictionary(x => x.TeacherId!.Value);
			foreach (var row in unavailable)
				byTeacher[row.EmployeeId].SourceEntityId.ShouldBe(row.Id);
			await unit.CompleteAsync();
		}

		public async Task RunAsync()
		{
			await EnsureDefaultTestUserHasTenantWideScopeAsync();
			var (first, _) = await SeedAsync(StaffCount);
			using var commands = new SqlCommandCount();
			var mixed = new List<(string Route, int Days, Func<Task<HttpResponseMessage>> Send)>();
			output.WriteLine($"Local in-process HTTP client, PostgreSQL on loopback, {StaffCount} staff, {first:yyyy-MM-dd} to {first.AddDays(DateCount - 1):yyyy-MM-dd}, {markedOffsets.Length} accepted punch days per staff member.");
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

			await MeasureMixedAsync(mixed, commands);
			commands.FullPunchReads.ShouldBe(0);

			var employeeId = (await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(
				$"/api/hr/attendance/register/grouped?startDate={first:yyyy-MM-dd}&endDate={first:yyyy-MM-dd}&search={Uri.EscapeDataString(StaffPrefix)}&maxResultCount=1&includeDays=false", JsonOptions))!.Items.Single().EmployeeId;
			await MeasureAsync("expanded employee days", DateCount, 1, () => Client.GetAsync(
				$"/api/hr/attendance/register/grouped?startDate={first:yyyy-MM-dd}&endDate={first.AddDays(DateCount - 1):yyyy-MM-dd}&employeeId={employeeId}&maxResultCount=1"), includeDays: true);
			commands.FullPunchReads.ShouldBeGreaterThan(0);

			async Task MeasureAsync(string route, int dayCount, int size, Func<Task<HttpResponseMessage>> send, bool includeDays = false)
			{
				var cold = await SampleAsync(checkPayload: true);
				if (size == 50 && !includeDays)
					mixed.Add((route, dayCount, send));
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
						var marked = markedOffsets.Count(offset => offset < dayCount);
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

		private async Task MeasureMixedAsync(
			List<(string Route, int Days, Func<Task<HttpResponseMessage>> Send)> routes, SqlCommandCount commands)
		{
			// Run one monthly and one annual reader per route in each round.
			// EF diagnostics are process-wide, so count commands across the whole round.
			routes.Count.ShouldBe(4);
			var timings = routes.Select(_ => new double[Samples]).ToArray();
			var queryCounts = new int[Samples];
			for (var round = 0; round < Samples; round++)
			{
				var before = commands.Count;
				var elapsed = await Task.WhenAll(routes.Select(route => ReadPageAsync(route.Send, route.Days)));
				queryCounts[round] = commands.Count - before;
				for (var i = 0; i < routes.Count; i++)
					timings[i][round] = elapsed[i];
			}

			output.WriteLine($"Mixed reads, concurrency {routes.Count}, commands per round {queryCounts.Min()}-{queryCounts.Max()}.");
			for (var i = 0; i < routes.Count; i++)
			{
				var sorted = timings[i].Order().ToArray();
				double Quantile(double fraction) => sorted[(int)Math.Ceiling(sorted.Length * fraction) - 1];
				output.WriteLine($"Mixed {routes[i].Route}, {routes[i].Days} days, page 50, warm n={Samples}, p50 {Quantile(.50):F0} ms, p95 {Quantile(.95):F0} ms, p99 {Quantile(.99):F0} ms, errors 0, timeouts 0.");
			}

			async Task<double> ReadPageAsync(Func<Task<HttpResponseMessage>> send, int days)
			{
				var start = Stopwatch.GetTimestamp();
				using var response = await send();
				var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
				response.EnsureSuccessStatusCode();
				var page = (await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions))!;
				page.TotalCount.ShouldBe(StaffCount);
				page.Items.Count.ShouldBe(50);
				var marked = markedOffsets.Count(offset => offset < days);
				page.Items.ShouldAllBe(row => row.Days.Count == 0 && row.RecordedDays == days && row.Present == marked);
				return elapsed;
			}
		}

		private async Task<(DateOnly First, Guid[] EmployeeIds)> SeedAsync(int staffCount, SchoolSeed? school = null,
			DateOnly? start = null, bool seedMarks = true, string? exportSchool = null, int[]? punchOffsets = null)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			var tenantId = school?.Id ?? Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(school?.YearId ?? Factory.SeededAcademicYearId);
			var first = start ?? DateOnly.FromDateTime(year.StartDate);
			var shift = await services.GetRequiredService<IRepository<EmployeeWorkShift, Guid>>().GetAsync(school?.ShiftId ?? Factory.SeededShiftId);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var template = school?.Template ?? await db.Set<Employee>().AsNoTracking().FirstAsync(employee => employee.TenantId == tenantId);
			var employees = Enumerable.Range(0, staffCount).Select(index =>
			{
				var values = db.Entry(template).CurrentValues.Clone();
				values[nameof(Employee.Id)] = Guid.NewGuid();
				if (school is not null)
				{
					values[nameof(Employee.TenantId)] = tenantId;
					values[nameof(Employee.RoleId)] = school.RoleId;
					values[nameof(Employee.ShiftId)] = shift.Id;
					values[nameof(Employee.ReportingManagerId)] = null;
					values[nameof(Employee.ReportingManagerUserId)] = null;
				}
				values[nameof(Employee.UserId)] = null;
				values[nameof(Employee.EmployeeCode)] = $"CAP{index:D4}";
				values[nameof(Employee.FirstName)] = exports ? exportSchool : "Capacity";
				if (exports) values[nameof(Employee.Department)] = index % 2 == 0 ? "Science" : "Arts";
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
			var punches = employees.SelectMany(employee =>
				(punchOffsets ?? markedOffsets).Select(offset =>
				{
					var date = first.AddDays(offset);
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
				}));
			await unit.CompleteAsync();
			if (!seedMarks) return (first, employees.Select(employee => employee.Id).ToArray());
			// Bound tracking and post-commit events when seeding dense histories.
			var attendance = services.GetRequiredService<IRepository<EmployeeAttendance, Guid>>();
			foreach (var batch in punches.Chunk(2_000))
			{
				using var write = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
				await attendance.InsertManyAsync(batch);
				await write.CompleteAsync();
			}
			return (first, employees.Select(employee => employee.Id).ToArray());
		}
	}

	private sealed class SqlCommandCount : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
	{
		private readonly IDisposable all;
		private readonly List<IDisposable> subscriptions = [];
		private int count;
		private int staffReads;
		private int policyReads;
		public int StaffReads => Volatile.Read(ref staffReads);
		public int PolicyReads => Volatile.Read(ref policyReads);
		private int availabilityReads;
		public int AvailabilityReads => Volatile.Read(ref availabilityReads);
		private int shiftReads;
		public int ShiftReads => Volatile.Read(ref shiftReads);
		private int shiftLocks;
		public int ShiftLocks => Volatile.Read(ref shiftLocks);
		public ConcurrentQueue<double> SchoolLockStatementMs { get; } = new();
		private readonly ConcurrentQueue<double>? transactionCommitsMs;
		private int fullPunchReads;
		private int groupedPunchReads;
		private readonly bool trackPunches;
		private int trackedPunches;
		public int TrackedPunches => Volatile.Read(ref trackedPunches);
		private int trackedStaff;
		private readonly IReadOnlySet<Guid>? staff;
		public int Count => Volatile.Read(ref count);
		public int FullPunchReads => Volatile.Read(ref fullPunchReads);
		public int GroupedPunchReads => Volatile.Read(ref groupedPunchReads);
		public int TrackedStaff => Volatile.Read(ref trackedStaff);

		public SqlCommandCount(IReadOnlySet<Guid>? staff = null, ConcurrentQueue<double>? transactionCommitsMs = null, bool trackPunches = false)
		{
			this.staff = staff;
			this.trackPunches = trackPunches;
			this.transactionCommitsMs = transactionCommitsMs;
			all = DiagnosticListener.AllListeners.Subscribe(this);
		}

		public void OnNext(DiagnosticListener listener)
		{
			if (listener.Name == "Microsoft.EntityFrameworkCore")
				subscriptions.Add(listener.Subscribe(this, name => name == RelationalEventId.CommandExecuted.Name ||
					((staff != null || trackPunches) && name == CoreEventId.StartedTracking.Name) ||
					(transactionCommitsMs != null && name == RelationalEventId.TransactionCommitted.Name)));
		}

		public void OnNext(KeyValuePair<string, object?> value)
		{
			if (transactionCommitsMs != null && value.Key == RelationalEventId.TransactionCommitted.Name &&
				value.Value is TransactionEndEventData commit)
				transactionCommitsMs.Enqueue(commit.Duration.TotalMilliseconds);
			if (trackPunches && value.Key == CoreEventId.StartedTracking.Name &&
				value.Value is EntityEntryEventData { EntityEntry.Entity: EmployeeAttendance })
				Interlocked.Increment(ref trackedPunches);
			if (staff != null && value.Key == CoreEventId.StartedTracking.Name &&
				value.Value is EntityEntryEventData { EntityEntry.Entity: Employee employee } && staff.Contains(employee.Id))
				Interlocked.Increment(ref trackedStaff);
			if (value.Key != RelationalEventId.CommandExecuted.Name) return;
			Interlocked.Increment(ref count);
			if (value.Value is not CommandExecutedEventData data) return;
			var sql = data.Command.CommandText;
			if (sql.Contains("INSERT INTO \"HR_PayrollInputRevisions\"", StringComparison.Ordinal))
				SchoolLockStatementMs.Enqueue(data.Duration.TotalMilliseconds);
			if (sql.Contains("FROM \"AppEmployees\"", StringComparison.Ordinal))
			{
				if (sql.Contains("FOR UPDATE", StringComparison.Ordinal)) Interlocked.Increment(ref shiftLocks);
				else Interlocked.Increment(ref staffReads);
			}
			if (sql.Contains("FROM \"HR_AttendancePolicies\"", StringComparison.Ordinal))
				Interlocked.Increment(ref policyReads);
			if (sql.Contains("FROM \"HR_EmployeeShiftAssignments\"", StringComparison.Ordinal))
				Interlocked.Increment(ref shiftReads);
			if (sql.Contains("FROM \"academic_TeacherAvailabilities\"", StringComparison.Ordinal))
				Interlocked.Increment(ref availabilityReads);
			if (!sql.Contains("\"AppEmployeeAttendances\"", StringComparison.Ordinal)) return;
			if (data.Command.CommandText.Contains("\"ResolvedPunchInUtc\"", StringComparison.Ordinal))
				Interlocked.Increment(ref fullPunchReads);
			if (data.Command.CommandText.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase))
				Interlocked.Increment(ref groupedPunchReads);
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
	public AttendanceRegisterCapacityPostgresFactAttribute(string variable = AttendanceRegisterCapacityPostgresFactory.Variable)
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
			Skip = $"Set {variable} to an empty, disposable loopback payroll_tests_* database.";
	}
}

internal sealed class AttendanceRegisterCapacityPostgresFactory(string variable = AttendanceRegisterCapacityPostgresFactory.Variable) : PayrollPostgresTestFactory
{
	internal const string Variable = "HR_ATTENDANCE_REGISTER_CAPACITY_TEST_POSTGRES";
	internal const string BulkVariable = "HR_ATTENDANCE_BULK_TEST_POSTGRES";
	protected override string ConnectionVariable => variable;
}
