using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Common;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Linq;
using Volo.Abp.Timing;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

// Query fixtures use an in-memory SQLite connection, not a school database or a
// database service. Repository filters model the existing tenant boundary.
public class AttendanceRegisterLookupPerformance_Tests(ITestOutputHelper output)
{
	[Fact]
	public async Task Monthly_locks_use_one_read_and_locked_snapshots_take_priority_over_issued_slips()
	{
		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync();
		var recorder = new ReadRecorder();
		await using var db = new LookupDb(new DbContextOptionsBuilder<LookupDb>()
			.UseSqlite(connection).AddInterceptors(recorder).Options);
		await db.Database.EnsureCreatedAsync();
		var date = new DateOnly(2026, 6, 10);
		var slips = Enumerable.Range(0, 4).Select(_ => new SalarySlip(Guid.NewGuid(), db.TenantId, Guid.NewGuid(),
			"2026-06", [], [], DateTime.UtcNow)).ToArray();
		foreach (var slip in slips.Take(3)) slip.FinalizeSlip();
		slips[1].RecordPayment(DateTimeOffset.UtcNow, "Synthetic", Guid.NewGuid(), Guid.NewGuid());
		db.AddRange(slips);
		db.AddRange(
			new PayrollRunItemSnapshot(Guid.NewGuid(), db.TenantId, "2026-06", slips[2].EmployeeId) { IsLocked = true },
			new PayrollRunItemSnapshot(Guid.NewGuid(), db.TenantId, "2026-06", slips[3].EmployeeId),
			new PayrollRunItemSnapshot(Guid.NewGuid(), Guid.NewGuid(), "2026-06", slips[3].EmployeeId) { IsLocked = true });
		await db.SaveChangesAsync();
		var reader = new AttendanceLockReader(null!, Repository<SalarySlip>(db),
			Repository<PayrollRunItemSnapshot>(db),
			new AsyncQueryableExecuter([new EfCoreAsyncQueryableProvider()]));

		recorder.Commands.Clear();
		var locks = await reader.BuildLockLookupAsync(slips.Select(slip => (slip.EmployeeId, date)));
		recorder.Commands.Single().ShouldContain("UNION ALL");
		locks[(slips[0].EmployeeId, "2026-06")].Reason.ShouldBe("Payroll finalized for 2026-06.");
		locks[(slips[1].EmployeeId, "2026-06")].Reason.ShouldBe("Payroll finalized for 2026-06.");
		locks[(slips[2].EmployeeId, "2026-06")].Reason.ShouldBe("Payroll locked for 2026-06.");
		locks[(slips[3].EmployeeId, "2026-06")].IsLocked.ShouldBeFalse();
	}

	[Fact]
	public async Task Attendance_writes_read_month_and_day_locks_once_and_keep_validation_order()
	{
		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync();
		var recorder = new ReadRecorder();
		await using var db = new LookupDb(new DbContextOptionsBuilder<LookupDb>()
			.UseSqlite(connection).AddInterceptors(recorder).Options);
		await db.Database.EnsureCreatedAsync();
		var today = new DateOnly(2026, 6, 1);
		var future = today.AddDays(1);
		var locked = Guid.NewGuid();
		var open = Guid.NewGuid();
		db.AddRange(Lock(db.TenantId, today), Lock(db.TenantId, future), Lock(Guid.NewGuid(), today.AddDays(-1)),
			new PayrollRunItemSnapshot(Guid.NewGuid(), db.TenantId, "2026-06", locked) { IsLocked = true });
		await db.SaveChangesAsync();
		var days = Substitute.For<IStaffAttendanceDayLockRepository>();
		days.GetQueryableAsync().Returns(db.Set<StaffAttendanceDayLock>().AsQueryable());
		var reader = new AttendanceLockReader(days, Repository<SalarySlip>(db),
			Repository<PayrollRunItemSnapshot>(db),
			new AsyncQueryableExecuter([new EfCoreAsyncQueryableProvider()]));
		var clock = Substitute.For<IClock>();
		clock.Now.Returns(today.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc));
		var guard = new AttendancePayrollWriteGuard(null!, null!, clock, reader);

		async Task RejectAsync(Guid employee, DateOnly date, string code)
		{
			recorder.Commands.Clear();
			var failure = await Should.ThrowAsync<BusinessException>(() =>
				guard.EnsureEditableUnderFenceAsync([(open, today), (employee, date)]));
			failure.Code.ShouldBe(code);
			var sql = recorder.Commands.Single();
			sql.ShouldContain("UNION ALL");
			sql.ShouldContain("LockDate");
			sql.ShouldNotContain("LockedByUserId");
		}

		await RejectAsync(locked, future, HRErrorCodes.AttendancePayrollLocked);
		await RejectAsync(open, future, HRErrorCodes.TakeAttendanceFutureDateNotAllowed);
		await RejectAsync(open, today, HRErrorCodes.TakeAttendanceDayLocked);
		var otherDate = today.AddDays(-1);
		var state = await reader.ReadWriteLocksAsync([(locked, otherDate)], [otherDate]);
		state.DayLocked.ShouldBeFalse();
		state.Payroll.Values.Single().IsLocked.ShouldBeFalse();

		recorder.Commands.Clear();
		await guard.EnsureLeaveEditableUnderFenceAsync(open, today, future);
		recorder.Commands.Single().ShouldNotContain("LockDate");
	}

	[Fact]
	public async Task A_moved_or_excluded_holiday_hides_the_entire_central_range_in_one_read_per_date()
	{
		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync();
		var recorder = new ReadRecorder();
		await using var db = new LookupDb(new DbContextOptionsBuilder<LookupDb>()
			.UseSqlite(connection).AddInterceptors(recorder).Options);
		await db.Database.EnsureCreatedAsync();
		var date = new DateOnly(2026, 6, 10);
		var calendar = new WorkCalendarPolicy(Guid.NewGuid(), db.TenantId, Guid.NewGuid(), "Staff", HrPolicyStatus.Active,
			date.ToDateTime(TimeOnly.MinValue), null, Settings.AttendanceWeeklyOffPattern.SaturdaySunday, [],
			WorkCalendarHolidaySyncMode.LinkedWithOverrides);
		Holiday Central(int offset) => Holiday.Create(db.TenantId, calendar.AcademicYearId, "Central", Guid.NewGuid(),
			date.AddDays(offset), date.AddDays(offset + 1));
		var moved = Central(0);
		var excluded = Central(2);
		var plain = new WorkCalendarPolicy(Guid.NewGuid(), db.TenantId, calendar.AcademicYearId, "Snapshot", HrPolicyStatus.Active,
			date.ToDateTime(TimeOnly.MinValue), null, Settings.AttendanceWeeklyOffPattern.SaturdaySunday, [], WorkCalendarHolidaySyncMode.Snapshot);
		db.AddRange(calendar, plain, moved, excluded, Central(4),
			new WorkCalendarHoliday(Guid.NewGuid(), db.TenantId, calendar.AcademicYearId, calendar.Id, date.AddDays(8),
				null, "Moved", WorkCalendarHolidaySource.CentralCalendar, moved.Id, true, null),
			new WorkCalendarHoliday(Guid.NewGuid(), db.TenantId, calendar.AcademicYearId, calendar.Id, date.AddDays(2),
				null, "Excluded", WorkCalendarHolidaySource.CentralCalendar, excluded.Id, false, null));
		await db.SaveChangesAsync();
		using var services = new ServiceCollection().AddSingleton<IAsyncQueryableExecuter>(
			new AsyncQueryableExecuter([new EfCoreAsyncQueryableProvider()])).BuildServiceProvider();
		var resolver = new WorkCalendarHolidayResolver(null!, Repository<WorkCalendarHoliday>(db), Repository<Holiday>(db))
			{ LazyServiceProvider = new AbpLazyServiceProvider(services) };

		recorder.Commands.Clear();
		foreach (var offset in new[] { 0, 1, 2, 3, 4, 5, 8 })
			(await resolver.IsHolidayAsync(calendar, date.AddDays(offset))).ShouldBe(offset is 4 or 5 or 8);
		recorder.Commands.Count.ShouldBe(7);

		// The batch read for a whole period follows the same rule. Offsets 3 and 4 are the weekend.
		recorder.Commands.Clear();
		var periods = await resolver.GetPeriodsAsync(db.Set<WorkCalendarPolicy>(), date, date.AddDays(8));
		recorder.Commands.Count.ShouldBe(1);
		periods.Keys.ShouldBe([calendar.Id, plain.Id], ignoreOrder: true);
		Enumerable.Range(0, 9).Where(offset => !periods[calendar.Id].IsWorkingDay(date.AddDays(offset))).ShouldBe([3, 4, 5, 8]);
		Enumerable.Range(0, 9).Where(offset => !periods[plain.Id].IsWorkingDay(date.AddDays(offset))).ShouldBe([3, 4]);
	}

	[Fact]
	public async Task Ordinary_workday_checks_both_holiday_sources_once_without_loading_staff_or_policies()
	{
		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync();
		var recorder = new ReadRecorder();
		await using var db = new LookupDb(new DbContextOptionsBuilder<LookupDb>()
			.UseSqlite(connection).AddInterceptors(recorder).Options);
		await db.Database.EnsureCreatedAsync();
		var date = new DateOnly(2026, 6, 10);
		db.AddRange(Holiday.Create(Guid.NewGuid(), Guid.NewGuid(), "Other school", Guid.NewGuid(), date, date),
			new WorkCalendarHoliday(Guid.NewGuid(), db.TenantId, Guid.NewGuid(), Guid.NewGuid(), date,
				null, "Excluded", WorkCalendarHolidaySource.CentralCalendar, Guid.NewGuid(), false, null));
		await db.SaveChangesAsync();
		using var services = new ServiceCollection().AddSingleton<IAsyncQueryableExecuter>(
			new AsyncQueryableExecuter([new EfCoreAsyncQueryableProvider()])).BuildServiceProvider();
		var employees = Substitute.For<IRepository<Employee, Guid>>();
		var reader = new StaffHolidayReader(Repository<Holiday>(db), Repository<WorkCalendarHoliday>(db), employees)
			{ LazyServiceProvider = new AbpLazyServiceProvider(services) };

		recorder.Commands.Clear();
		(await reader.ReadAsync([(Guid.NewGuid(), date)])).ShouldBeEmpty();
		recorder.Commands.Count.ShouldBe(1);
		await employees.DidNotReceive().GetQueryableAsync();
	}

	private static IRepository<T, Guid> Repository<T>(LookupDb db) where T : class, Volo.Abp.Domain.Entities.IEntity<Guid>
	{
		var repository = Substitute.For<IRepository<T, Guid>>();
		repository.GetQueryableAsync().Returns(db.Set<T>().AsQueryable());
		return repository;
	}

	[Fact]
	public void Summary_counts_each_locked_date_once_when_payroll_day_locks_and_holidays_overlap()
	{
		var id = Guid.NewGuid();
		var days = Enumerable.Range(0, 6).Select(new DateOnly(2028, 2, 28).AddDays).ToList();
		var holiday = new RegisterCalendarDay(new HolidayInfo("Closed"), null, false, null);
		var summaries = new RegisterSummaries(
			new() { [id] = new EmployeeProjection { EmployeeId = id } }, days,
			new() { [(id, days[1])] = holiday, [(id, days[2])] = holiday, [(id, days[3])] = holiday });

		// Feb 28 and 29 are payroll locked. Mar 1 overlaps a day lock, Mar 2 is
		// a holiday only and Mar 3 is day locked. Mar 4 is editable.
		var result = summaries.Groups(new() { [(id, "2028-02")] = new(true, "Closed") },
			[days[1], days[2], days[4]]).Single();
		result.Holiday.ShouldBe(3);
		result.Locked.ShouldBe(5);
		result.Editable.ShouldBe(1);
		result.RecordedDays.ShouldBe(6);
	}

	[Fact]
	public async Task Calendar_reuse_respects_assignment_priority_inclusive_dates_and_school_years()
	{
		var tenant = Guid.NewGuid();
		var day = new DateOnly(2026, 1, 13);
		var start = day.ToDateTime(TimeOnly.MinValue);
		var employee = RegisterEmployee(tenant, day, 1);
		var year = new AcademicYear(Guid.NewGuid(), tenant, "2026", start, start.AddDays(12));
		var next = new AcademicYear(Guid.NewGuid(), tenant, "Next", start.AddDays(6), start.AddDays(20));
		var years = Substitute.For<IRepository<AcademicYear, Guid>>();
		years.GetQueryableAsync().Returns(new[] { year, next }.AsQueryable());
		var assignments = Substitute.For<IRepository<HrPolicyAssignment, Guid>>();
		HrPolicyAssignment Assignment(int from, int to, int priority) =>
			new(Guid.NewGuid(), tenant, year.Id, HrPolicyAssignmentTargetType.Employee, employee.Id.ToString("D"),
				null, Guid.NewGuid(), Guid.NewGuid(), null, start.AddDays(from), start.AddDays(to), true, priority);
		var normal = Assignment(0, 12, 1);
		var temporary = Assignment(2, 3, 2);
		assignments.GetQueryableAsync().Returns(new[] { normal, temporary }.AsQueryable());
		var groups = Substitute.For<IGroupRepository>();
		groups.GetListWithDetailsAsync(year.Id).Returns(new List<Group>());
		using var services = new ServiceCollection().AddSingleton<IAsyncQueryableExecuter>(new AsyncQueryableExecuter([])).BuildServiceProvider();
		var provider = new AbpLazyServiceProvider(services);
		var resolver = new HrPolicyAssignmentResolver(assignments, groups) { LazyServiceProvider = provider };
		var calendars = new HrAttendanceWorkCalendarResolver(null!, years, null!, null!, resolver) { LazyServiceProvider = provider };
		using (await calendars.BeginReadBatchAsync([employee], day, day.AddDays(8)))
		{
			calendars.CanReuseAttendanceCalendar(employee.Id, day, day.AddDays(1)).ShouldBeFalse();
			await resolver.ResolveForEmployeeAsync(employee, year.Id, start, default, includeSteps: false);
			bool Same(int first, int last) => calendars.CanReuseAttendanceCalendar(employee.Id, day.AddDays(first), day.AddDays(last));
			Same(0, 1).ShouldBeTrue();
			Same(1, 2).ShouldBeFalse();
			Same(2, 3).ShouldBeTrue();
			Same(3, 4).ShouldBeFalse();
			Same(4, 5).ShouldBeTrue();
			Same(5, 6).ShouldBeFalse();
			calendars.CanReuseAttendanceCalendar(Guid.NewGuid(), day, day.AddDays(1)).ShouldBeFalse();
		}
		calendars.CanReuseAttendanceCalendar(employee.Id, day, day.AddDays(1)).ShouldBeFalse();
	}

	private static Employee RegisterEmployee(Guid tenant, DateOnly start, int i) =>
		new(Guid.NewGuid(), tenant, null, $"Staff{i:D2}",
			new EmployeeBasicInfo(null, "Staff", $"Staff{i:D2}", null, null,
				EmployeeStatusType.Active, null, null, null, null, null, null, null, null, null, null,
				$"TESTP{i:D4}A", i.ToString("D12"), null, null, null, null, null, start, null, null,
				Guid.NewGuid(), null, null, null, null, null, null),
			null, null);

	[Fact]
	public async Task Work_calendar_fallback_for_65_staff_uses_one_read_per_shared_lookup()
	{
		var tenant = Guid.NewGuid();
		var start = new DateOnly(2026, 1, 1);
		var dates = Enumerable.Range(0, 31).Select(start.AddDays).ToArray();
		var year = new AcademicYear(Guid.NewGuid(), tenant, "2026", new(2026, 1, 1), new(2026, 12, 31));
		var employees = Enumerable.Range(0, 65).Select(i => RegisterEmployee(tenant, start, i)).ToArray();
		var years = Substitute.For<IRepository<AcademicYear, Guid>>();
		years.GetQueryableAsync().Returns(new[] { year }.AsQueryable());
		var assignments = Substitute.For<IRepository<HrPolicyAssignment, Guid>>();
		assignments.GetQueryableAsync().Returns(Array.Empty<HrPolicyAssignment>().AsQueryable());
		var attendancePolicies = Substitute.For<IRepository<AttendancePolicy, Guid>>();
		attendancePolicies.GetQueryableAsync().Returns(Array.Empty<AttendancePolicy>().AsQueryable());
		var groups = Substitute.For<IGroupRepository>();
		groups.GetListWithDetailsAsync(year.Id).Returns(new List<Group>());
		var employeeRepository = Substitute.For<IRepository<Employee, Guid>>();
		employeeRepository.GetQueryableAsync().Returns(employees.AsQueryable());
		var calendarHolidays = Substitute.For<IRepository<WorkCalendarHoliday, Guid>>();
		calendarHolidays.GetQueryableAsync().Returns(Array.Empty<WorkCalendarHoliday>().AsQueryable());
		var holidays = Substitute.For<IRepository<Holiday, Guid>>();
		var holiday = Holiday.Create(tenant, Guid.NewGuid(), "Central holiday", Guid.NewGuid(), dates[10], dates[11]);
		holidays.GetQueryableAsync().Returns(new[] { holiday }.AsQueryable());

		var executer = new AsyncQueryableExecuter([]);
		using var services = new ServiceCollection().AddSingleton<IAsyncQueryableExecuter>(executer).BuildServiceProvider();
		var provider = new AbpLazyServiceProvider(services);
		var assignmentResolver = new HrPolicyAssignmentResolver(assignments, groups) { LazyServiceProvider = provider };
		var resolver = new HrAttendanceWorkCalendarResolver(employeeRepository, years, attendancePolicies, null!, assignmentResolver)
		{
			LazyServiceProvider = provider
		};
		// Reports prepare holidays before opening their calendar batch. The register already has one open.
		var holidayAssignments = new HrPolicyAssignmentResolver(assignments, groups) { LazyServiceProvider = provider };
		var holidayCalendars = new HrAttendanceWorkCalendarResolver(employeeRepository, years, attendancePolicies, null!, holidayAssignments)
		{
			LazyServiceProvider = provider
		};
		using var holidayServices = new ServiceCollection().AddSingleton<IAsyncQueryableExecuter>(executer)
			.AddSingleton(holidayCalendars)
			.AddSingleton(new HrPolicyResolver(null!, null!, null!, null!, null!, null!, holidayAssignments) { LazyServiceProvider = provider })
			.AddSingleton(new WorkCalendarHolidayResolver(null!, calendarHolidays, holidays)).BuildServiceProvider();
		var staffHolidays = new StaffHolidayReader(holidays, calendarHolidays, employeeRepository)
			{ LazyServiceProvider = new AbpLazyServiceProvider(holidayServices) };
		using var calendars = new ServiceCollection().AddSingleton(resolver).BuildServiceProvider();
		var reader = new AttendanceRegisterLookupReader(null!, holidays, calendarHolidays,
			new AbpLazyServiceProvider(calendars), staffHolidays, employeeRepository, executer);

		var lookup = await reader.BuildEmployeeCalendarLookupAsync(employees.Select(employee => employee.Id), dates);

		lookup.Count.ShouldBe(employees.Length * dates.Length);
		var holidaysOnly = lookup.Where(entry => entry.Value.Holiday is not null).ToList();
		holidaysOnly.Count.ShouldBe(130);
		holidaysOnly.ShouldAllBe(entry => (entry.Key.Date == dates[10] || entry.Key.Date == dates[11]) &&
			entry.Value.Holiday!.Name == "Central holiday");
		lookup.Values.ShouldAllBe(day => day.Policy == null && day.Issue == "attendancePolicyUnavailable");
		await employeeRepository.Received(1).GetQueryableAsync();
		await years.Received(1).GetQueryableAsync();
		await assignments.Received(1).GetQueryableAsync();
		await attendancePolicies.Received(1).GetQueryableAsync();
		await groups.Received(1).GetListWithDetailsAsync(year.Id);
		output.WriteLine("65 staff x 31 dates used one year, assignment and missing-policy lookup each.");

		var strict = await Should.ThrowAsync<BusinessException>(() =>
			reader.BuildEmployeeCalendarLookupAsync([employees[0].Id], dates, includeWeeklyOffs: true));
		strict.Code.ShouldBe(HRErrorCodes.DefaultAttendancePolicyRequired);
		await attendancePolicies.Received(2).GetQueryableAsync();

		employeeRepository.ClearReceivedCalls();
		using var report = await reader.OpenReportCalendarAsync(employees.Select(person => person.Id).ToArray(), dates[0], dates[^1]);
		report.Holidays.Count.ShouldBe(130);
		await employeeRepository.Received(1).GetQueryableAsync();
	}

	[Theory]
	[InlineData(1)]
	[InlineData(31)]
	[InlineData(366)]
	public async Task Day_locks_use_one_projected_query_and_match_per_date_reads(int days)
	{
		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync();
		var recorder = new ReadRecorder();
		await using var db = new LookupDb(new DbContextOptionsBuilder<LookupDb>()
			.UseSqlite(connection).AddInterceptors(recorder).Options);
		await db.Database.EnsureCreatedAsync();
		var start = new DateOnly(2026, 1, 1);
		var dates = Enumerable.Range(0, days).Select(start.AddDays).ToArray();
		for (var i = 0; i < days; i++)
		{
			if (i % 3 != 2) db.Add(Lock(db.TenantId, dates[i]));
			db.Add(Lock(Guid.NewGuid(), dates[i]));
		}
		db.Add(Lock(db.TenantId, start.AddDays(-1)));
		await db.SaveChangesAsync();
		var repository = Substitute.For<IStaffAttendanceDayLockRepository>();
		repository.GetQueryableAsync().Returns(_ => Task.FromResult(db.Set<StaffAttendanceDayLock>().AsNoTracking().AsQueryable()));
		repository.FindAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(call =>
			db.Set<StaffAttendanceDayLock>().AsNoTracking().FirstOrDefaultAsync(x => x.LockDate == call.Arg<DateOnly>()));
		var reader = new AttendanceLockReader(repository, null!, null!,
			new AsyncQueryableExecuter([new EfCoreAsyncQueryableProvider()]));
		var withDuplicates = dates.Concat(dates.Take(2)).ToArray();

		recorder.Commands.Clear();
		var baseline = new HashSet<DateOnly>();
		foreach (var date in withDuplicates.Distinct())
			if (await repository.FindAsync(date) != null) baseline.Add(date);
		recorder.Commands.Count.ShouldBe(days);
		var pageDates = dates.Take(Math.Min(7, days)).ToArray();
		foreach (var date in pageDates)
			await repository.FindAsync(date);
		recorder.Commands.Count.ShouldBe(days + pageDates.Length);

		recorder.Commands.Clear();
		var actual = await reader.BuildDayLockLookupAsync(withDuplicates);
		actual.SetEquals(baseline).ShouldBeTrue();
		actual.Count.ShouldBe(Enumerable.Range(0, days).Count(i => i % 3 != 2));
		recorder.Commands.Count.ShouldBe(1);
		recorder.Commands.Single().ShouldContain("LockDate");
		recorder.Commands.Single().ShouldNotContain("LockedByUserId");
		output.WriteLine($"SQLite dates={days}, grouped lock reads={days}->1, ungrouped={days + pageDates.Length}->1; locked/unlocked values and tenant parity verified.");
		recorder.Commands.Clear();
		(await reader.BuildDayLockLookupAsync([])).ShouldBeEmpty();
		recorder.Commands.ShouldBeEmpty();
	}

	[Fact]
	public async Task Holiday_overlap_is_filtered_in_SQL_with_inclusive_boundaries_and_tenant_parity()
	{
		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync();
		var recorder = new ReadRecorder();
		await using var db = new LookupDb(new DbContextOptionsBuilder<LookupDb>()
			.UseSqlite(connection).AddInterceptors(recorder).Options);
		await db.Database.EnsureCreatedAsync();
		var start = new DateOnly(2026, 6, 10);
		var end = start.AddDays(2);
		Holiday HolidayRow(Guid tenant, string name, DateOnly from, DateOnly to) =>
			Holiday.Create(tenant, Guid.NewGuid(), name, Guid.NewGuid(), from, to);
		db.AddRange(
			HolidayRow(db.TenantId, "Ends at start", start.AddDays(-2), start),
			HolidayRow(db.TenantId, "Starts at end", end, end.AddDays(2)),
			HolidayRow(db.TenantId, "Outside", end.AddDays(1), end.AddDays(5)),
			HolidayRow(Guid.NewGuid(), "Other tenant", start, end));
		await db.SaveChangesAsync();
		var repository = Substitute.For<IRepository<Holiday, Guid>>();
		repository.GetQueryableAsync().Returns(_ => Task.FromResult(db.Set<Holiday>().AsNoTracking().AsQueryable()));
		var reader = CreateReader(repository);
		recorder.Commands.Clear();
		var actual = await reader.BuildHolidayLookupAsync([end, start, start]);
		actual.Keys.OrderBy(x => x).ShouldBe([start, end]);
		actual[start].Name.ShouldBe("Ends at start");
		actual[end].Name.ShouldBe("Starts at end");
		recorder.Commands.Count.ShouldBe(1);
		recorder.Commands.Single().ShouldContain("\"StartDate\" <=");
		recorder.Commands.Single().ShouldContain("\"EndDate\" >=");
		recorder.Commands.Clear();
		(await reader.BuildHolidayLookupAsync([])).ShouldBeEmpty();
		recorder.Commands.ShouldBeEmpty();
	}

	[Fact]
	public async Task Production_queries_translate_to_Npgsql_without_opening_a_connection()
	{
		await using var db = new LookupDb(new DbContextOptionsBuilder<LookupDb>()
			.UseNpgsql("Host=127.0.0.1;Port=1;Database=translation_only;Username=translation_only;Timeout=1").Options);
		var sql = new List<string>();
		var executer = Substitute.For<IAsyncQueryableExecuter>();
		executer.ToListAsync(Arg.Any<IQueryable<DateOnly>>(), Arg.Any<CancellationToken>()).Returns(call =>
		{
			sql.Add(call.Arg<IQueryable<DateOnly>>().ToQueryString());
			return Task.FromResult(new List<DateOnly>());
		});
		executer.ToListAsync(Arg.Any<IQueryable<Holiday>>(), Arg.Any<CancellationToken>()).Returns(call =>
		{
			sql.Add(call.Arg<IQueryable<Holiday>>().ToQueryString());
			return Task.FromResult(new List<Holiday>());
		});
		var locks = Substitute.For<IStaffAttendanceDayLockRepository>();
		locks.GetQueryableAsync().Returns(db.Set<StaffAttendanceDayLock>().AsQueryable());
		var holidays = Substitute.For<IRepository<Holiday, Guid>>();
		holidays.GetQueryableAsync().Returns(db.Set<Holiday>().AsQueryable());
		var lockReader = new AttendanceLockReader(locks, null!, null!, executer);
		var reader = CreateReader(holidays, executer);
		await lockReader.BuildDayLockLookupAsync([new(2026, 6, 1), new(2026, 6, 30)]);
		await reader.BuildHolidayLookupAsync([new(2026, 6, 1), new(2026, 6, 30)]);
		sql.Count.ShouldBe(2);
		sql[0].ShouldContain("ANY");
		sql[0].ShouldNotContain("LockedByUserId");
		sql.ShouldAllBe(query => query.Contains("TenantId"));
		sql[1].ShouldContain("IsDeleted");
		sql[1].ShouldContain("\"StartDate\" <=");
		sql[1].ShouldContain("\"EndDate\" >=");
		db.Database.GetDbConnection().State.ShouldBe(System.Data.ConnectionState.Closed);
	}

	private static AttendanceRegisterLookupReader CreateReader(
		IRepository<Holiday, Guid> holidays,
		IAsyncQueryableExecuter? executer = null) =>
		new(null!, holidays, null!, null!, null!, null!,
			executer ?? new AsyncQueryableExecuter([new EfCoreAsyncQueryableProvider()]));

	private static StaffAttendanceDayLock Lock(Guid tenant, DateOnly date) =>
		new(Guid.NewGuid(), tenant, date, Guid.NewGuid(), DateTime.UtcNow);

	private sealed class LookupDb(DbContextOptions<LookupDb> options) : DbContext(options)
	{
		public Guid TenantId { get; } = Guid.NewGuid();
		protected override void OnModelCreating(ModelBuilder model)
		{
			model.Entity<SalarySlip>(row =>
			{
				row.Ignore(x => x.ExtraProperties);
				row.Ignore(x => x.Earnings);
				row.Ignore(x => x.Deductions);
				row.Ignore(x => x.EmployerContributions);
				row.HasQueryFilter(x => x.TenantId == TenantId && !x.IsDeleted);
			});
			model.Entity<PayrollRunItemSnapshot>(row =>
			{
				row.Ignore(x => x.ExtraProperties);
				row.HasQueryFilter(x => x.TenantId == TenantId && !x.IsDeleted);
			});
			model.Entity<WorkCalendarPolicy>(row =>
			{
				row.Ignore(x => x.ExtraProperties);
				row.HasQueryFilter(x => x.TenantId == TenantId && !x.IsDeleted);
			});
			model.Entity<WorkCalendarHoliday>(row =>
			{
				row.Ignore(x => x.ExtraProperties);
				row.HasQueryFilter(x => x.TenantId == TenantId && !x.IsDeleted);
			});
			model.Entity<StaffAttendanceDayLock>(row =>
			{
				row.HasKey(x => x.Id);
				row.Ignore(x => x.ExtraProperties);
				row.HasQueryFilter(x => x.TenantId == TenantId);
			});
			model.Entity<Holiday>(row =>
			{
				row.HasKey(x => x.Id);
				row.Ignore(x => x.ExtraProperties);
				row.Ignore(x => x.AudienceIds);
				row.HasQueryFilter(x => x.TenantId == TenantId && !x.IsDeleted);
			});
		}
	}

	private sealed class ReadRecorder : DbCommandInterceptor
	{
		public List<string> Commands { get; } = [];
		public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
			CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
		{
			Commands.Add(command.CommandText);
			return ValueTask.FromResult(result);
		}
	}
}
