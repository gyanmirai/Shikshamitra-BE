using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterPostgresCapacity_Tests
{
	private const string MixedVariable = "HR_ATTENDANCE_REGISTER_MIXED_TEST_POSTGRES";

	[AttendanceMixedFact]
	public async Task Measures_register_reads_during_corrections_in_two_schools()
	{
		using var factory = new MixedFactory();
		await new Scenario(factory, output, dense: true).RunMixedSchoolsAsync();
	}

	private sealed class AttendanceMixedFactAttribute : FactAttribute
	{
		public AttendanceMixedFactAttribute()
		{
			if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MixedVariable)))
				Skip = $"Set {MixedVariable} to an empty, disposable loopback payroll_tests_* database.";
		}
	}

	private sealed class MixedFactory : PayrollPostgresTestFactory
	{
		protected override string ConnectionVariable => MixedVariable;
	}

	private sealed partial class Scenario
	{
		private sealed record SchoolSeed(Guid Id, Guid YearId, Guid RoleId, Guid ShiftId, Employee Template);

		private sealed record School(HttpClient Client, string Name, DateOnly First, Guid Employee, HashSet<Guid> Staff)
		{
			public string Remark(int round) => $"{Name} check {round}";
			public string Url(int days) =>
				$"/api/hr/attendance/register/grouped?startDate={First:yyyy-MM-dd}&endDate={First.AddDays(days - 1):yyyy-MM-dd}";
		}

		public async Task RunMixedSchoolsAsync()
		{
			using var a = Factory.CreateClient();
			using var b = Factory.CreateClient();
			var schools = new[] { await CreateSchoolAsync(a, "East"), await CreateSchoolAsync(b, "West") };
			var routes = new[] { Route.Direct, Route.EditablePresent, Route.Detail, Route.Correction };
			schools[0].Staff.Overlaps(schools[1].Staff).ShouldBeFalse();
			output.WriteLine($"PostgreSQL loopback, two schools, each {StaffCount} employees x {markedOffsets.Length} days, eight concurrent requests.");
			foreach (var route in routes)
			foreach (var school in schools)
			{
				var first = await SendAsync(school, route, 0);
				output.WriteLine($"First {school.Name} {route} {first.Elapsed:F0} ms, db {first.Db:F1} ms, db-open {first.Open:F1} ms.");
				first.Error.ShouldBeNull();
			}

			using var commands = new SqlCommandCount();
			var samples = new List<Sample>();
			var started = Stopwatch.GetTimestamp();
			var rounds = Environment.GetEnvironmentVariable("HR_ATTENDANCE_REGISTER_SUSTAINED") == "1" ? 100 : Samples;
			for (var round = 1; round <= rounds; round++)
			{
				// Keep at most one writer per school so detail reads see either adjacent revision.
				var requests = from school in schools from route in routes select SendAsync(school, route, round);
				samples.AddRange(await Task.WhenAll(requests));
			}
			Report(samples.ToArray(), Stopwatch.GetElapsedTime(started).TotalSeconds, commands.Count);
			foreach (var school in schools)
			{
				var detail = await school.Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(
					$"{school.Url(1)}&employeeId={school.Employee}&includeDays=true", JsonOptions);
				var saved = detail!.Items.Single().Days.Single();
				saved.Remarks.ShouldBe(school.Remark(rounds));
				saved.HoursWorked.ShouldBe("07:55"); // 09:05 to 17:00, unaffected by remark edits.
			}
			await Task.WhenAll(schools.Select(school => VerifyCompetingCorrectionsAsync(school, rounds)));
			output.WriteLine("Verified two concurrent corrections per school on the same employee day.");
		}

		private async Task VerifyCompetingCorrectionsAsync(School school, int rounds)
		{
			var writes = await Task.WhenAll(SendAsync(school, Route.Correction, rounds + 1),
				SendAsync(school, Route.Correction, rounds + 2));
			foreach (var write in writes) write.Error.ShouldBeNull();

			var detail = await school.Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(
				$"{school.Url(1)}&employeeId={school.Employee}&includeDays=true", JsonOptions);
			var row = detail!.Items.Single();
			row.EmployeeId.ShouldBe(school.Employee);
			var day = row.Days.Single();
			day.Remarks.ShouldBeOneOf(school.Remark(rounds + 1), school.Remark(rounds + 2));
			day.HoursWorked.ShouldBe("07:55");
			day.Status.ShouldBe(AttendanceRegisterStatus.Present);
		}

		private async Task<Sample> SendAsync(School school, Route route, int round)
		{
			await Task.Yield();
			int days = route switch { Route.Direct => DateCount, Route.EditablePresent => 31, _ => 1 };
			int offset = round % (StaffCount / 50) * 50;
			var url = school.Url(days);
			using var request = route switch
			{
				Route.Direct => new HttpRequestMessage(HttpMethod.Get, $"{url}&skipCount={offset}&maxResultCount=50&includeDays=false"),
				Route.EditablePresent => new HttpRequestMessage(HttpMethod.Get,
					$"{url}&status=Present&payrollState=Editable&skipCount={offset}&maxResultCount=50&includeDays=false"),
				Route.Detail => new HttpRequestMessage(HttpMethod.Get, $"{url}&employeeId={school.Employee}&includeDays=true"),
				_ => new HttpRequestMessage(HttpMethod.Post, "/api/hr/attendance/register/adjust")
				{
					Content = JsonContent.Create(new
					{
						employeeId = school.Employee, attendanceDate = $"{school.First:yyyy-MM-dd}",
						inPunchEdit = new { operation = "keep" }, outPunchEdit = new { operation = "keep" },
						remarks = school.Remark(round), reason = "Synthetic attendance correction"
					}, options: JsonOptions)
				}
			};
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
			var started = Stopwatch.GetTimestamp();
			try
			{
				using var response = await school.Client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
				var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
				if (!response.IsSuccessStatusCode) return Failed($"HTTP {(int)response.StatusCode}");
				if (route == Route.Correction)
				{
					var result = await response.Content.ReadFromJsonAsync<AttendanceRegisterAdjustmentResult>(JsonOptions);
					if (result?.UpdatedCount != 1 || result.SkippedCount != 0 || result.Rows.Single().EmployeeId != school.Employee)
						return Failed($"correction rejected {result?.Rows.FirstOrDefault()?.ReasonCode}");
				}
				else
				{
					var page = await response.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions);
					if (page == null || !ValidPage(school, page, route, round, days, offset))
						return Failed("unexpected register scope, revision or totals");
				}
				return new(route, days, elapsed, null, Timing(response, "db"), Timing(response, "db-open"));
			}
			catch (OperationCanceledException) { return Failed("timeout"); }
			catch (Exception error) { return Failed(error.GetType().Name); }

			Sample Failed(string reason) => new(route, days, Stopwatch.GetElapsedTime(started).TotalMilliseconds,
				reason == "timeout" ? reason : $"{school.Name} {route} {reason}", null, null);
		}

		private bool ValidPage(School school, GroupedAttendanceRegisterResponse page, Route route, int round, int days, int offset)
		{
			if (route == Route.Detail)
			{
				var day = page.Items.Single().Days.Single();
				return page.TotalCount == 1 && day.EmployeeId == school.Employee && day.Status == AttendanceRegisterStatus.Present &&
					day.HoursWorked == "07:55" &&
					(round == 0 ? day.Remarks == null : day.Remarks == school.Remark(round - 1) || day.Remarks == school.Remark(round));
			}
			var present = markedOffsets.Count(day => day < days);
			var recorded = route == Route.EditablePresent ? present : days;
			return page.TotalCount == StaffCount && page.CurrentPage == offset / 50 + 1 &&
				page.Summary.StaffCount == StaffCount && page.Summary.Present == present * StaffCount &&
				page.Summary.NotMarked == (recorded - present) * StaffCount &&
				page.Items.Count == 50 && page.Items.Select(row => row.EmployeeId).Distinct().Count() == 50 &&
				page.Items.All(row => school.Staff.Contains(row.EmployeeId) && row.Days.Count == 0 &&
					row.RecordedDays == recorded && row.Present == present);
		}

		private async Task<School> CreateSchoolAsync(HttpClient client, string name, DateOnly? punchDate = null, int count = StaffCount)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			var current = services.GetRequiredService<ICurrentTenant>();
			var units = services.GetRequiredService<IUnitOfWorkManager>();
			var provider = services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>();
			Guid id;
			using (current.Change(null))
			using (var host = units.Begin(requiresNew: true))
			{
				var tenant = await services.GetRequiredService<TenantManager>().CreateAsync($"Attendance-{name}");
				await services.GetRequiredService<ITenantRepository>().InsertAsync(tenant, autoSave: true);
				id = tenant.Id;
				await host.CompleteAsync();
			}
			// Copy only synthetic template values. Both schools intentionally share codes, names and dates.
			Employee template;
			AcademicYear year;
			using (current.Change(Guid.Parse(TestAuthHandler.TestTenantId)))
			using (var source = units.Begin(requiresNew: true))
			{
				var db = await provider.GetDbContextAsync();
				template = await db.Set<Employee>().AsNoTracking().FirstAsync();
				var original = punchDate is { } day
					? await db.Set<AcademicYear>().SingleAsync(y => y.StartDate <= day.ToDateTime(TimeOnly.MinValue) &&
						y.EndDate >= day.ToDateTime(TimeOnly.MinValue))
					: await db.Set<AcademicYear>().SingleAsync(y => y.Id == Factory.SeededAcademicYearId);
				var values = db.Entry(original).CurrentValues.Clone();
				values[nameof(AcademicYear.Id)] = Guid.NewGuid();
				values[nameof(AcademicYear.TenantId)] = id;
				year = (AcademicYear)values.ToObject();
				await source.CompleteAsync();
			}
			var user = Guid.NewGuid();
			var role = Guid.NewGuid();
			var shift = new EmployeeWorkShift(Guid.NewGuid(), id, "Day", new(9, 0), new(17, 0));
			using (current.Change(id))
			// Creating an academic year also initializes tenant-owned finance categories under a transaction lock.
			using (var school = units.Begin(requiresNew: true, isTransactional: true))
			{
				var db = await provider.GetDbContextAsync();
				db.AddRange(year, shift, new IdentityRole(role, "Staff", id),
					new IdentityUser(user, name, $"{name}@example.invalid", id),
					new UserScopeAssignment(Guid.NewGuid(), id, userId: user, description: "Attendance operator"));
				if (punchDate.HasValue || exports) ConfigureDevicePolicies(db, year, exportCalendar: exports);
				await db.SaveChangesAsync();
				await school.CompleteAsync();
			}
			client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, id.ToString());
			client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, user.ToString());
			var (first, employees) = await SeedAsync(count, new SchoolSeed(id, year.Id, role, shift.Id, template), punchDate,
				seedMarks: punchDate == null, exportSchool: name);
			return new School(client, name, first, employees[0], employees.ToHashSet());
		}
	}
}
