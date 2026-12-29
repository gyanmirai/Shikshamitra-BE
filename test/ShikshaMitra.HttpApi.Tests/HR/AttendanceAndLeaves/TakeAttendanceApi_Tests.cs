using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceTracking;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Settings;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class TakeAttendanceApi_Tests(ShikshaMitraApiTestFactory factory) : AttendanceApiTestBase(factory)
{
	private const string BaseUrl = "/api/hr/attendance/take-attendance";

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Attendance_operator_must_not_record_or_correct_their_own_attendance()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveEmployeeAsync($"SelfAttendance{Guid.NewGuid():N}",
			dateOfJoining: date.AddDays(-10).ToDateTime(TimeOnly.MinValue));
		await AssignCaptureModePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualStatus);
		var actor = employee.UserId!.Value;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			var school = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), school, userId: actor, description: "School attendance manager"));
			await unit.CompleteAsync();
			await services.GetRequiredService<IUserScopeService>().InvalidateUserScopeCacheAsync(actor);
		}
		using var manager = Factory.CreateClient();
		manager.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, actor.ToString());
		var attendanceDate = date.ToString("yyyy-MM-dd");
		var request = new { attendanceDate, entries = new[] { new { employeeId = employee.Id, statusWire = "PRESENT" } } };
		var url = $"{BaseUrl}/day?attendanceDate={attendanceDate}&search={employee.EmployeeCode}";
		var own = (await manager.GetFromJsonAsync<TakeAttendanceDayResponse>(url, JsonOptions))!.Items.Single();
		own.IsOwnAttendance.ShouldBeTrue();
		own.CanEditOwnAttendance.ShouldBeFalse();
		(await Client.GetFromJsonAsync<TakeAttendanceDayResponse>(url, JsonOptions))!.Items.Single().IsOwnAttendance.ShouldBeFalse();
		using var direct = await manager.PostAsJsonAsync($"{BaseUrl}/day/save", request);
		direct.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await direct.Content.ReadAsStringAsync());
		(await direct.Content.ReadAsStringAsync()).ShouldContain("HR:Attendance:020317");
		using var other = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", request);
		other.EnsureSuccessStatusCode();
		var attendance = await GetAttendanceAsync(employee.Id, date);
		using var edit = await manager.PostAsJsonAsync("/api/hr/attendance/register/adjust",
			new { attendanceId = attendance.Id, statusWire = "ABSENT", reason = "Correction" });
		edit.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await GetAttendanceAsync(employee.Id, date)).StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);

		using var scope2 = Factory.Services.CreateScope();
		var provider = scope2.ServiceProvider;
		var schoolId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var current = provider.GetRequiredService<ICurrentTenant>().Change(schoolId);
		var units = provider.GetRequiredService<IUnitOfWorkManager>();
		using (var unit = units.Begin(requiresNew: true))
		{
			var users = provider.GetRequiredService<IdentityUserManager>();
			var roles = provider.GetRequiredService<IdentityRoleManager>();
			if (await roles.FindByNameAsync("admin") is null)
				(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "admin", schoolId))).Succeeded.ShouldBeTrue();
			(await users.AddToRoleAsync(await users.GetByIdAsync(actor), "admin")).Succeeded.ShouldBeTrue();
			await unit.CompleteAsync();
		}
		(await manager.GetFromJsonAsync<TakeAttendanceDayResponse>(url, JsonOptions))!.Items.Single().CanEditOwnAttendance.ShouldBeTrue();
		using var noReason = await manager.PostAsJsonAsync($"{BaseUrl}/day/save", request);
		noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await noReason.Content.ReadAsStringAsync()).ShouldContain("HR:Attendance:020318");
		using var blankReason = await manager.PostAsJsonAsync("/api/hr/attendance/register/bulk-adjust",
			new { attendanceIds = new[] { attendance.Id }, statusWire = "ABSENT", reason = " " });
		blankReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await blankReason.Content.ReadAsStringAsync()).ShouldContain("HR:Attendance:020318");
		using var imported = await manager.PostAsJsonAsync("/api/hr/attendance/integration-runs", new AttendanceIntegrationRunRequestDto
		{
			ExternalCorrelationId = Guid.NewGuid().ToString("N"),
			FileName = $"self-{Guid.NewGuid():N}.json",
			Rows = [new AttendanceIntegrationRunRowDto
			{
				EmployeeId = employee.Id, AttendanceDate = attendanceDate, Status = EmployeeAttendanceStatusType.FullDayLeave
			}]
		}, JsonOptions);
		imported.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await imported.Content.ReadAsStringAsync()).ShouldContain("HR:Attendance:020317");
		using var allowed = await manager.PostAsJsonAsync($"{BaseUrl}/day/save", new
		{
			attendanceDate, selfEditReason = " Verified on duty log ",
			entries = new[] { new { employeeId = employee.Id, statusWire = "ABSENT" } }
		});
		allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());
		(await GetAttendanceAsync(employee.Id, date)).StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
		using (var read = units.Begin(requiresNew: true))
		{
			var audit = await provider.GetRequiredService<IRepository<HrAuditEvent, Guid>>()
				.GetAsync(x => x.EntityId == attendance.Id && x.ActorUserId == actor);
			audit.Reason.ShouldBe("Verified on duty log");
			audit.ChangedFieldsJson.ShouldNotBeNull().ShouldContain("status");
			await read.CompleteAsync();
		}
		using var adjusted = await manager.PostAsJsonAsync("/api/hr/attendance/register/adjust",
			new { attendanceId = attendance.Id, statusWire = "PRESENT", reason = "Checked duty log" });
		adjusted.EnsureSuccessStatusCode();
		(await GetAttendanceAsync(employee.Id, date)).StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
		using var final = units.Begin(requiresNew: true);
		(await provider.GetRequiredService<IRepository<HrAuditEvent, Guid>>()
			.AnyAsync(x => x.EntityId == attendance.Id && x.ActorUserId == actor && x.Reason == "Checked duty log")).ShouldBeTrue();
		await final.CompleteAsync();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task History_Should_Show_Approved_Future_Half_Day_Leave_And_Count_Half_A_Day()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var today = EmployeeTestHelper.SchoolToday;
		var employee = await CreateActiveEmployeeAsync($"FutureHalfDay{Guid.NewGuid():N}",
			dateOfJoining: today.AddDays(-10).ToDateTime(TimeOnly.MinValue));
		// A fixed offset from today can land on Christmas or an extended school break.
		var upcoming = await Client.GetFromJsonAsync<AttendanceEmployeeWiseResponse>(
			$"/api/attendance-tracking/employee-wise?employeeId={employee.Id:D}&startDate={today.AddDays(1):dd-MM-yyyy}&endDate={today.AddDays(45):dd-MM-yyyy}&page=1&pageSize=50", JsonOptions);
		var workingDay = upcoming!.Items.First(row => row.Status == AttendanceTrackingStatus.NotMarked);
		var date = DateOnly.FromDateTime(DateTimeOffset.Parse(workingDay.Date, CultureInfo.InvariantCulture).Date);
		date.ShouldBeGreaterThan(today);
		await InsertLeaveForAttendanceAsync(employee.Id, date, date, EmployeeLeaveStatusType.Approved, halfDay: true);
		var result = await Client.GetFromJsonAsync<AttendanceEmployeeWiseResponse>(
			$"/api/attendance-tracking/employee-wise?employeeId={employee.Id:D}&startDate={date:dd-MM-yyyy}&endDate={date:dd-MM-yyyy}&page=1&pageSize=10", JsonOptions);
		result.ShouldNotBeNull();
		result.Items.Single().Status.ShouldBe(AttendanceTrackingStatus.ApprovedHalfDayLeave);
		result.AttendanceSummary.ApprovedLeave.ShouldBe(0.5m);
		result.AttendanceSummary.Absent.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Save_day_without_status_or_punch_edits_must_not_mark_present()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveEmployeeAsync($"MissingStatus{Guid.NewGuid():N}",
			dateOfJoining: date.AddDays(-10).ToDateTime(TimeOnly.MinValue));
		await AssignCaptureModePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualStatus);
		var response = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new
		{
			attendanceDate = date.ToString("yyyy-MM-dd"),
			entries = new[] { new { employeeId = employee.Id, remarks = "Note only" } }
		});
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var day = await Client.GetFromJsonAsync<TakeAttendanceDayResponse>(
			$"{BaseUrl}/day?attendanceDate={date:yyyy-MM-dd}&search={employee.EmployeeCode}", JsonOptions);
		day!.Items.Single().Status.ShouldBe(TakeAttendanceStatus.NotMarked);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Canonical_punches_survive_a_remarks_edit_and_register_recalculates_after_correction()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveEmployeeAsync($"CanonicalTiming{Guid.NewGuid():N}",
			dateOfJoining: date.AddDays(-10).ToDateTime(TimeOnly.MinValue));
		await AssignCaptureModePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualWithTime);
		await ConfigureAsync("Asia/Kolkata", seedShift: true);
		try
		{
			var day = await Client.GetFromJsonAsync<TakeAttendanceDayResponse>(
				$"{BaseUrl}/day?attendanceDate={date:yyyy-MM-dd}&search={employee.EmployeeCode}", JsonOptions);
			day!.Items.Single().RequiresExplicitPunchEdit.ShouldBeFalse();
			var saved = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new
			{
				attendanceDate = date.ToString("yyyy-MM-dd"),
				entries = new[] { new { employeeId = employee.Id, statusWire = "PRESENT",
					inPunchEdit = new { operation = "replace", value = "09:07:30.123456" },
					outPunchEdit = new { operation = "replace", value = "17:00:00" } } }
			});
			saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
			var initial = await ReadTimingAsync();
			initial.Timing!.CountedMissedSeconds.ShouldBe(450.123456m);
			initial.Timing.SchoolLocalTimeIn.ShouldBe("09:07:30.123456");
			var table = await Client.PostAsJsonAsync("/api/hr/table-query", new
			{
				table = "hr-attendance-register", offset = 0, size = 10,
				query = new { startDate = date.ToString("yyyy-MM-dd"), endDate = date.ToString("yyyy-MM-dd"), employeeId = employee.Id },
				criteria = new { filters = new[] { new { column = "employeeName", type = "contains", value = employee.EmployeeCode } } }
			}, JsonOptions);
			table.StatusCode.ShouldBe(HttpStatusCode.OK, await table.Content.ReadAsStringAsync());
			var displayed = (await table.Content.ReadFromJsonAsync<GroupedAttendanceRegisterResponse>(JsonOptions))!.Items.Single().Days.Single();
			displayed.Timing!.CountedMissedSeconds.ShouldBe(450.123456m);
			var original = await GetAttendanceAsync(employee.Id, date);
			var revision = await ReadRevisionAsync();

			var stale = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new
			{
				attendanceDate = date.ToString("yyyy-MM-dd"),
				entries = new[] { new { employeeId = employee.Id, statusWire = "PRESENT", inTime = "09:07", outTime = "17:00" } }
			});
			stale.StatusCode.ShouldBe(HttpStatusCode.Conflict, await stale.Content.ReadAsStringAsync());

			var note = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new
			{
				attendanceDate = date.ToString("yyyy-MM-dd"),
				entries = new[] { new { employeeId = employee.Id, remarks = "Verified in clock",
					inPunchEdit = new { operation = "keep" }, outPunchEdit = new { operation = "keep" } } }
			});
			note.StatusCode.ShouldBe(HttpStatusCode.OK, await note.Content.ReadAsStringAsync());
			var annotated = await GetAttendanceAsync(employee.Id, date);
			annotated.Remarks.ShouldBe("Verified in clock");
			annotated.ResolvedPunchInUtc.ShouldBe(original.ResolvedPunchInUtc);
			annotated.PayrollFactsChangedAt.ShouldBe(original.PayrollFactsChangedAt);
			(await ReadRevisionAsync()).ShouldBe(revision);

			using var oldRegisterEditor = await Client.PostAsJsonAsync("/api/hr/attendance/register/adjust", new
			{
				attendanceId = initial.AttendanceId, statusWire = "PRESENT", inTime = "09:07", outTime = "17:00"
			});
			oldRegisterEditor.StatusCode.ShouldBe(HttpStatusCode.OK);
			var skipped = await oldRegisterEditor.Content.ReadFromJsonAsync<AttendanceRegisterAdjustmentResult>(JsonOptions);
			skipped!.Rows.Single().ReasonCode.ShouldBe("attendanceEditorRefreshRequired");

			await ConfigureAsync("Asia/Dubai");
			var correction = await Client.PostAsJsonAsync("/api/hr/attendance/register/adjust", new
			{
				attendanceId = initial.AttendanceId, statusWire = "PRESENT", reason = "Synthetic punch correction",
				inPunchEdit = new { operation = "replace", value = $"{date.AddDays(-1):yyyy-MM-dd}T15:34:45-12:00" },
				outPunchEdit = new { operation = "keep" }
			});
			correction.StatusCode.ShouldBe(HttpStatusCode.OK, await correction.Content.ReadAsStringAsync());
			(await correction.Content.ReadFromJsonAsync<AttendanceRegisterAdjustmentResult>(JsonOptions))!.UpdatedCount.ShouldBe(1);
			var updated = await GetAttendanceAsync(employee.Id, date);
			updated.AcceptedSchoolTimeZoneId.ShouldBe("Asia/Kolkata");
			updated.ResolvedPunchOutUtc.ShouldBe(original.ResolvedPunchOutUtc);
			updated.TimeIn.ShouldBe(new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 4, 45)), TimeSpan.Zero));
			updated.ResolvedPunchInUtc.ShouldBe(new DateTimeOffset(date.ToDateTime(new TimeOnly(3, 34, 45)), TimeSpan.Zero));
			(await ReadRevisionAsync()).ShouldNotBe(revision);
			(await ReadTimingAsync()).Timing!.CountedMissedSeconds.ShouldBe(285m);
		}
		finally
		{
			await ConfigureAsync(ShikshaMitraSettingDefinitionProvider.DefaultHrReportingTimeZone);
		}

		async Task<AttendanceRegisterRowDto> ReadTimingAsync()
		{
			var response = await Client.GetAsync($"/api/hr/attendance/register?startDate={date:yyyy-MM-dd}&endDate={date:yyyy-MM-dd}&employeeId={employee.Id}");
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			return (await response.Content.ReadFromJsonAsync<AttendanceRegisterResponse>(JsonOptions))!.Items.Single();
		}

		async Task<Guid> ReadRevisionAsync()
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			return await services.GetRequiredService<IPayrollInputRevisionStore>().ReadMonthAsync($"{date:yyyy-MM}");
		}

		async Task ConfigureAsync(string zone, bool seedShift = false)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var settings = services.GetRequiredService<ISettingManager>();
			await settings.SetForTenantAsync(tenantId, ShikshaMitraSettingDefinitionProvider.HrReportingTimeZone, zone, forceToSet: true);
			if (seedShift)
			{
				var shift = new EmployeeWorkShift(Guid.NewGuid(), tenantId, $"Synthetic timing {Guid.NewGuid():N}", new(9, 0), new(17, 0));
				await services.GetRequiredService<IRepository<EmployeeWorkShift, Guid>>().InsertAsync(shift);
				await services.GetRequiredService<IRepository<EmployeeShiftAssignment, Guid>>()
					.InsertAsync(new EmployeeShiftAssignment(Guid.NewGuid(), employee.Id, shift, date));
			}
			await unit.CompleteAsync();
		}
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Day_Should_Combine_Case_Insensitive_Department_And_Group_Before_Paging(bool isTeaching)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var marker = $"Dept{Guid.NewGuid():N}"[..12];
		var joined = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		var teachingA = await EmployeeTestHelper.CreateEmployeeAsync(Client, marker + "A", true, joined, "Science");
		var nonTeaching = await EmployeeTestHelper.CreateEmployeeAsync(Client, marker + "B", false, joined, "Science");
		var teachingC = await EmployeeTestHelper.CreateEmployeeAsync(Client, marker + "C", true, joined, "Science");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, teachingA.Id);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, nonTeaching.Id);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, teachingC.Id);
		using (var services = Factory.Services.CreateScope())
		using (services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
		using (var unit = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var persisted = await services.ServiceProvider.GetRequiredService<IRepository<Employee, Guid>>().GetAsync(teachingA.Id);
			persisted.Department.ShouldBe("Science");
			persisted.EmployeeStatusType.ShouldBe(EmployeeStatusType.Active);
			persisted.DateOfJoining.ShouldBe(new DateOnly(2026, 1, 1));
			(persisted.FirstName ?? string.Empty).ShouldContain(marker);
			await unit.CompleteAsync();
		}
		var query = $"{BaseUrl}/day?attendanceDate=2026-04-11&department=%20cIeN%20&isTeaching={isTeaching.ToString().ToLowerInvariant()}&search={marker}&maxResultCount=1";
		var controlResponse = await Client.GetAsync(query.Replace("%20cIeN%20", "Science"));
		controlResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var control = (await controlResponse.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions))!;
		control.TotalCount.ShouldBe(isTeaching ? 2 : 1);
		var response = await Client.GetAsync(query + "&skipCount=0");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var first = (await response.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions))!;
		first.TotalCount.ShouldBe(isTeaching ? 2 : 1);
		first.Items.Count.ShouldBe(1);
		first.Items.All(row => row.IsTeaching == isTeaching).ShouldBeTrue();
		if (!isTeaching) first.Items.Single().EmployeeId.ShouldBe(nonTeaching.Id);

		var nextResponse = await Client.GetAsync(query + "&skipCount=1");
		nextResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var next = (await nextResponse.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions))!;
		next.TotalCount.ShouldBe(first.TotalCount);
		next.Items.Count.ShouldBe(isTeaching ? 1 : 0);
		if (isTeaching) next.Items.Single().EmployeeId.ShouldNotBe(first.Items.Single().EmployeeId);

		var emptyResponse = await Client.GetAsync(query.Replace("cIeN", "missing-department"));
		emptyResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var empty = (await emptyResponse.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions))!;
		empty.TotalCount.ShouldBe(0);
		empty.Items.ShouldBeEmpty();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Day_Should_Aggregate_The_Filtered_Roster_And_Load_Only_Page_Details()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var marker = $"Paged{Guid.NewGuid():N}"[..12];
		var joined = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		var date = new DateOnly(2026, 4, 11);
		var present = await CreateActiveEmployeeAsync(marker + "A", dateOfJoining: joined);
		var onLeave = await CreateActiveEmployeeAsync(marker + "B", dateOfJoining: joined);
		var pending = await CreateActiveEmployeeAsync(marker + "C", dateOfJoining: joined);
		await InsertAttendanceForTestAsync(present.Id, date, EmployeeAttendanceStatusType.Present, "Page notes");
		await InsertLeaveForAttendanceAsync(onLeave.Id, date, date, EmployeeLeaveStatusType.Approved);

		var url = $"{BaseUrl}/day?attendanceDate={date:yyyy-MM-dd}&search={marker}&maxResultCount=1";
		TakeAttendanceDayResponse first;
		using (var attendanceSql = new SelectCommandCapture("EmployeeAttendances"))
		{
			first = (await Client.GetFromJsonAsync<TakeAttendanceDayResponse>(url, JsonOptions))!;
			attendanceSql.Commands.ShouldContain(sql => sql.Contains("GROUP BY") && sql.Contains("COUNT("));
			attendanceSql.Commands.ShouldContain(sql => sql.Contains("Remarks") && sql.Contains("EmployeeId"));
			attendanceSql.Commands.ShouldNotContain(sql => sql.Contains("Remarks") && sql.Contains("CreationTime"));
		}
		first.TotalCount.ShouldBe(3);
		first.Items.Single().EmployeeId.ShouldBe(present.Id);
		first.Items.Single().Remarks.ShouldBe("Page notes");
		first.Summary.Present.ShouldBe(1);
		first.Summary.OnLeave.ShouldBe(1);
		first.Summary.NotMarked.ShouldBe(1);

		var next = (await Client.GetFromJsonAsync<TakeAttendanceDayResponse>(url + "&skipCount=1", JsonOptions))!;
		next.Items.Single().EmployeeId.ShouldBe(onLeave.Id);
		next.Items.Single().Status.ShouldBe(TakeAttendanceStatus.OnLeave);
		JsonSerializer.Serialize(next.Summary).ShouldBe(JsonSerializer.Serialize(first.Summary));

		var empty = (await Client.GetFromJsonAsync<TakeAttendanceDayResponse>(url + "&skipCount=3", JsonOptions))!;
		empty.Items.ShouldBeEmpty();
		empty.TotalCount.ShouldBe(3);
		JsonSerializer.Serialize(empty.Summary).ShouldBe(JsonSerializer.Serialize(first.Summary));

		var query = new HrOperationalTableQueryRequest
		{
			Table = "hr-manual-attendance",
			Query = JsonSerializer.SerializeToElement(new { attendanceDate = $"{date:yyyy-MM-dd}", search = marker }),
			Size = 1,
			Criteria = new() { Sorts = [new() { Column = "fullName", Direction = "desc" }] }
		};
		using var sorted = await Client.PostAsJsonAsync("/api/hr/table-query", query, JsonOptions);
		sorted.StatusCode.ShouldBe(HttpStatusCode.OK, await sorted.Content.ReadAsStringAsync());
		var sortedPage = (await sorted.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions))!;
		sortedPage.TotalCount.ShouldBe(3);
		sortedPage.Items.Single().EmployeeId.ShouldBe(pending.Id);

		using var denied = Factory.CreateClient();
		denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.Reports.Export);
		using var deniedResponse = await denied.PostAsJsonAsync("/api/hr/table-query", query, JsonOptions);
		deniedResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Day_Should_Find_The_Displayed_Name_Without_A_Middle_Name()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var marker = $"Teacher{Guid.NewGuid():N}"[..15];
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, marker,
			dateOfJoining: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		employee.MiddleName.ShouldBeNullOrWhiteSpace();
		var search = Uri.EscapeDataString($"{employee.FirstName} {employee.LastName}".ToUpperInvariant());

		var response = await Client.GetAsync($"{BaseUrl}/day?attendanceDate=2026-04-10&search={search}");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var day = await response.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions);
		day!.Items.Single().EmployeeId.ShouldBe(employee.Id);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Take_Attendance_Endpoints_When_Permissions_Are_Missing()
	{
		var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(
			AlwaysGrantPermissionChecker.TestPermissionsHeader,
			"__none__");

		var readResponse = await client.GetAsync(
			$"{BaseUrl}/day?attendanceDate=2026-05-23");
		var saveResponse = await client.PostAsJsonAsync(
			$"{BaseUrl}/day/save",
			new TakeAttendanceSaveInput
			{
				AttendanceDate = "2026-05-23",
				Entries = []
			},
			JsonOptions);
		var lockResponse = await client.PostAsync(
			$"{BaseUrl}/day/lock?attendanceDate=2026-05-23",
			content: null);
		var unlockResponse = await client.DeleteAsync(
			$"{BaseUrl}/day/lock?attendanceDate=2026-05-23");

		readResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		saveResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		lockResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		unlockResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Day_Should_Return_Holiday_Metadata_For_Seeded_Break()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"HolidayDay{Guid.NewGuid():N}";
		var (holidayDate, holiday) = SeededAttendanceCalendar.LongHoliday(EmployeeTestHelper.SchoolToday);
		await CreateActiveEmployeeAsync(
			marker,
			dateOfJoining: holidayDate.AddDays(-1).ToDateTime(TimeOnly.MinValue));

		var response = await Client.GetAsync(
			$"{BaseUrl}/day?attendanceDate={holidayDate:dd-MM-yyyy}&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(marker)}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize day attendance response");

		payload.IsHoliday.ShouldBeTrue();
		payload.HolidayName.ShouldNotBeNull();
		payload.HolidayName.ShouldContain(holiday);
		var row = payload.Items.Single();
		row.IsHoliday.ShouldBeTrue();
		row.HolidayName.ShouldNotBeNull();
		row.HolidayName.ShouldContain(holiday);
		row.HolidayReason.ShouldNotBeNull();
		row.HolidayReason.ShouldContain("Holiday:");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Day_Should_Auto_Fill_Approved_Full_Day_Leave_As_OnLeave()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateOnly(2026, 4, 11);
		var employee = await CreateActiveEmployeeAsync(
			$"OnLeaveFull{Guid.NewGuid():N}",
			dateOfJoining: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		var leaveId = await InsertLeaveForAttendanceAsync(
			employee.Id,
			attendanceDate,
			attendanceDate,
			EmployeeLeaveStatusType.Approved);

		var response = await Client.GetAsync(
			$"{BaseUrl}/day?attendanceDate={attendanceDate:dd-MM-yyyy}&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(employee.FirstName)}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize day attendance response");
		var row = payload.Items.Single(x => x.EmployeeId == employee.Id);

		row.Status.ShouldBe(TakeAttendanceStatus.OnLeave);
		row.IsApprovedLeave.ShouldBeTrue();
		row.ApprovedLeaveId.ShouldBe(leaveId);
		row.ApprovedLeaveKind.ShouldBe("FullDay");
		row.ApprovedLeaveLabel.ShouldBe("On Leave");
		row.Source.ShouldBe("approved_leave");
		payload.Summary.OnLeave.ShouldBe(1);
		payload.Summary.NotMarked.ShouldBe(0);
		payload.Summary.Absent.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Day_Should_Auto_Fill_Approved_Half_Day_Leave_Metadata()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateOnly(2026, 4, 11);
		var employee = await CreateActiveEmployeeAsync(
			$"OnLeaveHalf{Guid.NewGuid():N}",
			dateOfJoining: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		await InsertLeaveForAttendanceAsync(
			employee.Id,
			attendanceDate,
			attendanceDate,
			EmployeeLeaveStatusType.Approved,
			halfDay: true);

		var response = await Client.GetAsync(
			$"{BaseUrl}/day?attendanceDate={attendanceDate:dd-MM-yyyy}&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(employee.FirstName)}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize day attendance response");
		var row = payload.Items.Single(x => x.EmployeeId == employee.Id);

		row.Status.ShouldBe(TakeAttendanceStatus.OnLeave);
		row.IsApprovedLeave.ShouldBeTrue();
		row.ApprovedLeaveKind.ShouldBe("HalfDay");
		row.ApprovedLeaveLabel.ShouldBe("On Leave (Half Day)");
		payload.Summary.OnLeave.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Day_Should_Keep_Manual_Attendance_When_Approved_Leave_Exists()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateOnly(2026, 4, 11);
		var employee = await CreateActiveEmployeeAsync(
			$"OnLeaveOverride{Guid.NewGuid():N}",
			dateOfJoining: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		await InsertLeaveForAttendanceAsync(
			employee.Id,
			attendanceDate,
			attendanceDate,
			EmployeeLeaveStatusType.Approved);

		await InsertAttendanceForTestAsync(
			employee.Id,
			attendanceDate,
			EmployeeAttendanceStatusType.Present,
			"Manual override");

		var response = await Client.GetAsync(
			$"{BaseUrl}/day?attendanceDate={attendanceDate:dd-MM-yyyy}&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(employee.FirstName)}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize day attendance response");
		var row = payload.Items.Single(x => x.EmployeeId == employee.Id);

		row.Status.ShouldBe(TakeAttendanceStatus.Present);
		row.IsApprovedLeave.ShouldBeTrue();
		row.Source.ShouldBe("manual");
		row.Warnings.ShouldContain(x => x.Contains("Approved leave exists", StringComparison.OrdinalIgnoreCase));
		payload.Summary.OnLeave.ShouldBe(0);
		payload.Summary.Present.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task SaveDay_Should_Reject_Approved_Leave_Attendance_Mutation()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateOnly(2026, 4, 11);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(
			Client,
			$"OnLeaveSaveBlocked{Guid.NewGuid():N}",
			dateOfJoining: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		await InsertLeaveForAttendanceAsync(
			employee.Id,
			attendanceDate,
			attendanceDate,
			EmployeeLeaveStatusType.Approved);

		var response = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new TakeAttendanceSaveInput
		{
			AttendanceDate = attendanceDate.ToString("dd-MM-yyyy"),
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = employee.Id,
					StatusWire = "PRESENT",
					InTime = "09:00",
					OutTime = "17:00",
					Remarks = "Approved leave mutation must be rejected"
				}
			]
		}, JsonOptions);

		var body = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.Conflict, body);
		body.ShouldContain(HRErrorCodes.TakeAttendanceApprovedLeaveMutationNotAllowed);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Approved_Leave_Should_Remain_OnLeave_After_Rejected_Save_RoundTrip()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateOnly(2026, 4, 11);
		var employee = await CreateActiveEmployeeAsync(
			$"OnLeaveRoundTrip{Guid.NewGuid():N}",
			dateOfJoining: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		var leaveId = await InsertLeaveForAttendanceAsync(
			employee.Id,
			attendanceDate,
			attendanceDate,
			EmployeeLeaveStatusType.Approved);
		var dayUrl =
			$"{BaseUrl}/day?attendanceDate={attendanceDate:dd-MM-yyyy}&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(employee.FirstName)}";

		var initial = await Client.GetFromJsonAsync<TakeAttendanceDayResponse>(dayUrl, JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize initial leave attendance");
		initial.Items.Single(x => x.EmployeeId == employee.Id).Status.ShouldBe(TakeAttendanceStatus.OnLeave);

		var saveResponse = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new TakeAttendanceSaveInput
		{
			AttendanceDate = attendanceDate.ToString("dd-MM-yyyy"),
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = employee.Id,
					StatusWire = "PRESENT",
					InTime = "09:00",
					OutTime = "17:00",
					Remarks = "Rejected override must not change approved leave"
				}
			]
		}, JsonOptions);
		saveResponse.StatusCode.ShouldBe(HttpStatusCode.Conflict);

		var afterRejectedSave = await Client.GetFromJsonAsync<TakeAttendanceDayResponse>(dayUrl, JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize leave attendance after rejected save");
		var row = afterRejectedSave.Items.Single(x => x.EmployeeId == employee.Id);
		row.Status.ShouldBe(TakeAttendanceStatus.OnLeave);
		row.IsApprovedLeave.ShouldBeTrue();
		row.ApprovedLeaveId.ShouldBe(leaveId);
		row.Source.ShouldBe("approved_leave");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Day_Should_Not_Auto_Fill_Approved_Leave_Outside_Selected_Date()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateOnly(2026, 4, 11);
		var employee = await CreateActiveEmployeeAsync(
			$"OnLeaveOutside{Guid.NewGuid():N}",
			dateOfJoining: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		await InsertLeaveForAttendanceAsync(
			employee.Id,
			attendanceDate.AddDays(1),
			attendanceDate.AddDays(1),
			EmployeeLeaveStatusType.Approved);

		var response = await Client.GetAsync(
			$"{BaseUrl}/day?attendanceDate={attendanceDate:dd-MM-yyyy}&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(employee.FirstName)}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize day attendance response");
		var row = payload.Items.Single(x => x.EmployeeId == employee.Id);

		row.Status.ShouldBe(TakeAttendanceStatus.NotMarked);
		row.IsApprovedLeave.ShouldBeFalse();
		payload.Summary.OnLeave.ShouldBe(0);
	}

	[Theory]
	[InlineData(EmployeeLeaveStatusType.Pending)]
	[InlineData(EmployeeLeaveStatusType.Reviewed)]
	[InlineData(EmployeeLeaveStatusType.Rejected)]
	[InlineData(EmployeeLeaveStatusType.Cancelled)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Day_Should_Not_Auto_Fill_Non_Approved_Leave(EmployeeLeaveStatusType status)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateOnly(2026, 4, 11);
		var employee = await CreateActiveEmployeeAsync(
			$"OnLeaveNonApproved{status}{Guid.NewGuid():N}",
			dateOfJoining: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		await InsertLeaveForAttendanceAsync(employee.Id, attendanceDate, attendanceDate, status);

		var response = await Client.GetAsync(
			$"{BaseUrl}/day?attendanceDate={attendanceDate:dd-MM-yyyy}&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(employee.FirstName)}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize day attendance response");
		var row = payload.Items.Single(x => x.EmployeeId == employee.Id);

		row.Status.ShouldBe(TakeAttendanceStatus.NotMarked);
		row.IsApprovedLeave.ShouldBeFalse();
		payload.Summary.OnLeave.ShouldBe(0);
	}

	[Theory]
	[MemberData(nameof(SeededAttendanceCalendar.Holidays), MemberType = typeof(SeededAttendanceCalendar))]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task SaveDay_Should_Reject_Holiday_Attendance(DateTime date, string holiday)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var employee = await EmployeeTestHelper.CreateEmployeeAsync(
			Client,
			$"HolidaySave{Guid.NewGuid():N}",
			dateOfJoining: date.AddDays(-1));

		var response = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new TakeAttendanceSaveInput
		{
			AttendanceDate = date.ToString("dd-MM-yyyy"),
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = employee.Id,
					StatusWire = "PRESENT",
					Remarks = "Holiday save should be rejected"
				}
			]
		}, JsonOptions);

		var body = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
		body.ShouldContain("HR:Attendance:020314");
		body.ShouldContain(holiday);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Day_Without_EducationMediumStageId()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveEmployeeAsync($"Roster{Guid.NewGuid():N}", date.AddDays(-10).ToDateTime(TimeOnly.MinValue));
		using var response = await Client.GetAsync(
			$"{BaseUrl}/day?attendanceDate={date:yyyy-MM-dd}&search={employee.EmployeeCode}&skipCount=0&maxResultCount=20");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
		var row = doc.RootElement.GetProperty("items").EnumerateArray().Single();
		row.GetProperty("employeeId").GetGuid().ShouldBe(employee.Id);
		row.TryGetProperty("shiftStartTime", out _).ShouldBeTrue();
		row.TryGetProperty("shiftEndTime", out _).ShouldBeTrue();
		row.TryGetProperty("shiftName", out _).ShouldBeTrue();
		row.GetProperty("status").ValueKind.ShouldBe(JsonValueKind.Number);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Not_Show_Employee_Before_Joining_Date_In_Day_Attendance()
	{
		var uniqueName = $"FutureJoiner{Guid.NewGuid():N}";
		var personalInfo = EmployeeTestHelper.BuildPersonalInfoRequest(uniqueName);
		personalInfo.FirstName = uniqueName;
		personalInfo.Doj = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
		var jsonData = JsonSerializer.Serialize(personalInfo, JsonOptions);

		using var content = new MultipartFormDataContent();
		content.Add(new StringContent(jsonData), "data");

		var createResponse = await Client.PostAsync("/api/employees/personal-info", content);
		createResponse.EnsureSuccessStatusCode();
		var created = await createResponse.Content.ReadFromJsonAsync<PersonalInfoResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create future-joining employee");

		var response = await Client.GetAsync(
			$"{BaseUrl}/day?attendanceDate=15-04-2026&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(uniqueName)}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize day attendance response");

		payload.Items.ShouldNotContain(x => x.EmployeeId == created.Id);
		payload.TotalCount.ShouldBe(0);
		payload.Summary.NotMarked.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Show_Left_Employee_For_Dates_Before_Status_Change()
	{
		var uniqueName = $"LeftHistory{Guid.NewGuid():N}";
		var created = await EmployeeTestHelper.CreateEmployeeAsync(Client, uniqueName);

		var leftRequest = new ChangeEmployeeStatusDto
		{
			EmployeeStatusType = EmployeeStatusType.Left,
			Remarks = "Historical attendance regression",
			EffectiveDate = DateOnly.FromDateTime(DateTime.UtcNow)
		};
		var statusResponse = await Client.PutAsJsonAsync($"/api/employees/{created.Id}/status", leftRequest, JsonOptions);
		statusResponse.EnsureSuccessStatusCode();

		var historicalDate = DateTime.UtcNow.AddDays(-1).ToString("dd-MM-yyyy");
		var response = await Client.GetAsync(
			$"{BaseUrl}/day?attendanceDate={historicalDate}&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(created.FirstName)}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize day attendance response");

		payload.Items.ShouldContain(x => x.EmployeeId == created.Id);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Left_Employee_Historical_Attendance_Should_Remain_Visible_And_Editable()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var uniqueName = $"LeftEditableHistory{Guid.NewGuid():N}";
		var historicalDate = SeededAttendanceCalendar.WorkingDay.ToDateTime(TimeOnly.MinValue);
		var created = await CreateActiveEmployeeAsync(
			uniqueName,
			dateOfJoining: historicalDate.AddDays(-1));
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, created.Id, EmployeeTestHelper.DefaultShiftId);

		var initialSave = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new TakeAttendanceSaveInput
		{
			AttendanceDate = historicalDate.ToString("dd-MM-yyyy"),
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = created.Id,
					StatusWire = "PRESENT",
					InTime = "09:00:00",
					OutTime = "17:00:00",
					Remarks = "Saved before employee left"
				}
			]
		}, JsonOptions);
		initialSave.StatusCode.ShouldBe(HttpStatusCode.OK);

		var leftRequest = new ChangeEmployeeStatusDto
		{
			EmployeeStatusType = EmployeeStatusType.Left,
			Remarks = "Historical attendance remains editable",
			EffectiveDate = DateOnly.FromDateTime(DateTime.UtcNow)
		};
		var statusResponse = await Client.PutAsJsonAsync($"/api/employees/{created.Id}/status", leftRequest, JsonOptions);
		statusResponse.EnsureSuccessStatusCode();

		var getResponse = await Client.GetAsync(
			$"{BaseUrl}/day?attendanceDate={historicalDate:dd-MM-yyyy}&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(created.FirstName)}");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await getResponse.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize day attendance response");
		var row = payload.Items.Single(x => x.EmployeeId == created.Id);
		row.Status.ShouldBe(TakeAttendanceStatus.Present);

		var editResponse = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new TakeAttendanceSaveInput
		{
			AttendanceDate = historicalDate.ToString("dd-MM-yyyy"),
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = created.Id,
					StatusWire = "ABSENT",
					InPunchEdit = new() { Operation = "clear" },
					OutPunchEdit = new() { Operation = "clear" },
					Remarks = "Historical correction after employee left"
				}
			]
		}, JsonOptions);
		editResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task SaveDay_Allows_The_Last_Working_Day_And_Rejects_Later_Attendance(int daysAfterLeaving)
	{
		var date = SeededAttendanceCalendar.WorkingDay;
		var created = await CreateActiveEmployeeAsync(
			$"LeftReject{Guid.NewGuid():N}", date.AddDays(-30).ToDateTime(TimeOnly.MinValue));
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, created.Id, EmployeeTestHelper.DefaultShiftId);
		var leftRequest = new ChangeEmployeeStatusDto
		{
			EmployeeStatusType = EmployeeStatusType.Left,
			Remarks = "Post-left attendance regression",
			EffectiveDate = date.AddDays(-daysAfterLeaving)
		};
		var statusResponse = await Client.PutAsJsonAsync($"/api/employees/{created.Id}/status", leftRequest, JsonOptions);
		statusResponse.EnsureSuccessStatusCode();

		var request = new TakeAttendanceSaveInput
		{
			AttendanceDate = date.ToString("dd-MM-yyyy"),
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = created.Id,
					StatusWire = "PRESENT",
					InTime = "09:00:00",
					OutTime = "17:00:00"
				}
			]
		};

		var response = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", request, JsonOptions);
		if (daysAfterLeaving == 0)
			response.StatusCode.ShouldBe(HttpStatusCode.OK);
		else
			await response.ShouldRejectAsync(HRErrorCodes.TakeAttendanceEmployeeNotActiveOnDate);
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var attendance = scope.ServiceProvider.GetRequiredService<IRepository<EmployeeAttendance, Guid>>();
		(await attendance.CountAsync(row => row.EmployeeId == created.Id)).ShouldBe(daysAfterLeaving == 0 ? 1 : 0);
		await unit.CompleteAsync();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Day_Should_Handle_Mixed_Capture_Modes_Without_Throwing()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var marker = $"MixedCapture{Guid.NewGuid():N}";
		var attendanceDate = DateTime.UtcNow.AddDays(-1);
		var manualStatusEmployee = await CreateActiveEmployeeAsync(
			$"{marker}Status",
			dateOfJoining: attendanceDate.AddDays(-10));
		var manualTimeEmployee = await CreateActiveEmployeeAsync(
			$"{marker}Time",
			dateOfJoining: attendanceDate.AddDays(-10));
		await AssignCaptureModePolicyAsync(manualStatusEmployee.Id, DateOnly.FromDateTime(attendanceDate), AttendanceCaptureMode.ManualStatus);
		await AssignCaptureModePolicyAsync(manualTimeEmployee.Id, DateOnly.FromDateTime(attendanceDate), AttendanceCaptureMode.ManualWithTime);

		var response = await Client.GetAsync(
			$"{BaseUrl}/day?attendanceDate={attendanceDate:dd-MM-yyyy}&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(marker)}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize day attendance response");

		payload.CaptureMode.ShouldBe("integrated");
		payload.Items.Single(x => x.EmployeeId == manualStatusEmployee.Id).CaptureMode.ShouldBe("manual_status");
		payload.Items.Single(x => x.EmployeeId == manualTimeEmployee.Id).CaptureMode.ShouldBe("manual_with_time");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task SaveDay_Should_Strip_Times_For_Manual_Status_Policy()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = SeededAttendanceCalendar.WorkingDay.ToDateTime(TimeOnly.MinValue);
		var employee = await CreateActiveEmployeeAsync(
			$"ManualStatusSave{Guid.NewGuid():N}",
			dateOfJoining: attendanceDate.AddDays(-10));
		await AssignCaptureModePolicyAsync(employee.Id, DateOnly.FromDateTime(attendanceDate), AttendanceCaptureMode.ManualStatus);

		var response = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new TakeAttendanceSaveInput
		{
			AttendanceDate = attendanceDate.ToString("dd-MM-yyyy"),
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = employee.Id,
					StatusWire = "PRESENT",
					InTime = "09:00:00",
					OutTime = "17:00:00"
				}
			]
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var attendance = await GetAttendanceAsync(employee.Id, DateOnly.FromDateTime(attendanceDate));
		attendance.TimeIn.ShouldBeNull();
		attendance.TimeOut.ShouldBeNull();
		attendance.Source.ShouldBe(AttendanceRecordSource.Manual);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task SaveDay_Should_Stamp_Manual_Time_Source_For_Manual_With_Time_Policy()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = SeededAttendanceCalendar.WorkingDay.ToDateTime(TimeOnly.MinValue);
		var attendanceDateOnly = DateOnly.FromDateTime(attendanceDate);
		var employee = await CreateActiveEmployeeAsync(
			$"ManualTimeSave{Guid.NewGuid():N}",
			dateOfJoining: attendanceDate.AddDays(-10));
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, employee.Id, EmployeeTestHelper.DefaultShiftId);
		await AssignCaptureModePolicyAsync(employee.Id, attendanceDateOnly, AttendanceCaptureMode.ManualWithTime);

		var response = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new TakeAttendanceSaveInput
		{
			AttendanceDate = attendanceDateOnly.ToString("yyyy-MM-dd"),
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = employee.Id,
					StatusWire = "PRESENT",
					InTime = "09:00:00",
					OutTime = "17:00:00"
				}
			]
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var attendance = await GetAttendanceAsync(employee.Id, attendanceDateOnly);
		attendance.TimeIn.ShouldNotBeNull();
		attendance.TimeOut.ShouldNotBeNull();
		DateOnly.FromDateTime(attendance.TimeIn.Value.Date).ShouldBe(attendanceDateOnly);
		DateOnly.FromDateTime(attendance.TimeOut.Value.Date).ShouldBe(attendanceDateOnly);
		attendance.Source.ShouldBe(AttendanceRecordSource.ManualTime);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task SaveDay_Should_Accept_Absent_Without_Punches_For_Manual_With_Time_Policy()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateTime(2026, 4, 9);
		var attendanceDateOnly = DateOnly.FromDateTime(attendanceDate);
		var employee = await CreateActiveEmployeeAsync(
			$"ManualAbsentZeroTime{Guid.NewGuid():N}",
			dateOfJoining: attendanceDate.AddDays(-10));
		await AssignCaptureModePolicyAsync(employee.Id, attendanceDateOnly, AttendanceCaptureMode.ManualWithTime);

		var response = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new TakeAttendanceSaveInput
		{
			AttendanceDate = attendanceDateOnly.ToString("yyyy-MM-dd"),
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = employee.Id,
					StatusWire = "ABSENT",
					InPunchEdit = new() { Operation = "clear" },
					OutPunchEdit = new() { Operation = "clear" }
				}
			]
		}, JsonOptions);
		var responseBody = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.OK, responseBody);

		var attendance = await GetAttendanceAsync(employee.Id, attendanceDateOnly);
		attendance.StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
		attendance.TimeIn.ShouldBeNull();
		attendance.TimeOut.ShouldBeNull();
		attendance.ResolvedPunchInUtc.ShouldBeNull();
		attendance.ResolvedPunchOutUtc.ShouldBeNull();
		await AssertAttendanceAvailabilityAsync(employee.Id, attendanceDateOnly);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task SaveDay_Should_Require_DateTime_Punches_To_Match_School_Date(bool matchesDate)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = SeededAttendanceCalendar.WorkingDay;
		var punchDate = matchesDate ? attendanceDate : attendanceDate.AddMonths(-1);
		var employee = await CreateActiveEmployeeAsync(
			$"ManualDateTimePunch{Guid.NewGuid():N}",
			dateOfJoining: attendanceDate.AddDays(-10).ToDateTime(TimeOnly.MinValue));
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, employee.Id, EmployeeTestHelper.DefaultShiftId);
		await AssignCaptureModePolicyAsync(employee.Id, attendanceDate, AttendanceCaptureMode.ManualWithTime);

		var response = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new TakeAttendanceSaveInput
		{
			AttendanceDate = attendanceDate.ToString("yyyy-MM-dd"),
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = employee.Id,
					StatusWire = "PRESENT",
					InTime = $"{punchDate:yyyy-MM-dd}T09:15:00+05:30",
					OutTime = $"{punchDate:yyyy-MM-dd}T17:45:00+05:30"
				}
			]
		}, JsonOptions);
		if (!matchesDate)
		{
			response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			(await response.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.AttendancePunchEditInvalid);
			return;
		}
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

		var attendance = await GetAttendanceAsync(employee.Id, attendanceDate);
		attendance.SchoolLocalTimeIn.ShouldBe(new TimeOnly(9, 15));
		attendance.SchoolLocalTimeOut.ShouldBe(new TimeOnly(17, 45));
		attendance.TimeIn.ShouldNotBeNull();
		attendance.TimeOut.ShouldNotBeNull();
		DateOnly.FromDateTime(attendance.TimeIn.Value.Date).ShouldBe(attendanceDate);
		DateOnly.FromDateTime(attendance.TimeOut.Value.Date).ShouldBe(attendanceDate);
		attendance.TimeIn.Value.TimeOfDay.ShouldBe(new TimeSpan(9, 15, 0));
		attendance.TimeOut.Value.TimeOfDay.ShouldBe(new TimeSpan(17, 45, 0));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Day_Should_Load_After_Archived_Assigned_Attendance_Policy_Falls_Back_To_Default()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var attendanceDate = new DateOnly(2026, 4, 11);
		var employee = await CreateActiveEmployeeAsync(
			$"ArchivedAttendancePolicy{Guid.NewGuid():N}",
			dateOfJoining: attendanceDate.AddDays(-10).ToDateTime(TimeOnly.MinValue));
		var policyContext = await AssignArchivableAttendancePolicyAsync(employee.Id, attendanceDate);

		var previewResponse = await Client.PostAsJsonAsync("/api/hr/policies/impact-preview", new HrPolicyImpactPreviewRequestDto
		{
			PolicyType = "attendance",
			PolicyId = policyContext.PolicyId,
			AcademicYearId = policyContext.AcademicYearId,
			Action = "archive"
		}, JsonOptions);
		previewResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var preview = await previewResponse.Content.ReadFromJsonAsync<HrPolicyImpactPreviewDto>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize policy impact preview response");
		preview.AffectedEmployeeCount.ShouldBeGreaterThan(0);
		preview.Warnings.ShouldContain(x => x.Code == HRErrorCodes.AffectedEmployees);
		preview.RequiresConfirmation.ShouldBeTrue();
		preview.ConfirmationToken.ShouldNotBeNullOrWhiteSpace();

		Client.DefaultRequestHeaders.Remove(HrPolicyImpactConfirmationService.HeaderName);
		Client.DefaultRequestHeaders.Add(HrPolicyImpactConfirmationService.HeaderName, preview.ConfirmationToken);
		try
		{
			var archiveResponse = await Client.DeleteAsync($"/api/hr/attendance/policies/{policyContext.PolicyId:D}");
			archiveResponse.StatusCode.ShouldBe(HttpStatusCode.NoContent);
		}
		finally
		{
			Client.DefaultRequestHeaders.Remove(HrPolicyImpactConfirmationService.HeaderName);
		}

		var response = await Client.GetAsync(
			$"{BaseUrl}/day?attendanceDate={attendanceDate:dd-MM-yyyy}&skipCount=0&maxResultCount=20&search={Uri.EscapeDataString(employee.FirstName)}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payload = await response.Content.ReadFromJsonAsync<TakeAttendanceDayResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to deserialize day attendance response");
		var row = payload.Items.Single(x => x.EmployeeId == employee.Id);
		row.Status.ShouldBe(TakeAttendanceStatus.NotMarked);
		row.Errors.ShouldBeEmpty();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task SaveDay_Should_Reject_Timestamp_AttendanceDate()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var response = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new TakeAttendanceSaveInput
		{
			AttendanceDate = "2026-06-01T22:15:34-07:00",
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = Guid.NewGuid(),
					StatusWire = "PRESENT",
					InTime = "09:00:00",
					OutTime = "17:00:00"
				}
			]
		}, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var payload = await response.Content.ReadAsStringAsync();
		payload.ShouldContain(HRErrorCodes.AttendanceInvalidDateFormat);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Work_Shift_Should_Reject_Overnight_Schedule_Before_Attendance()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var response = await Client.PostAsJsonAsync("/api/hr/work-shifts", new SaveWorkShiftInput
		{
			ShiftName = $"Overnight Manual Test {Guid.NewGuid():N}",
			StartTime = new TimeOnly(22, 0),
			EndTime = new TimeOnly(6, 0)
		}, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var payload = await response.Content.ReadAsStringAsync();
		payload.ShouldContain(HRErrorCodes.WorkShiftInvalid);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public void Attendance_Date_Changes_At_India_Midnight()
	{
		var midnight = new DateTime(2026, 12, 13, 18, 30, 0, DateTimeKind.Utc);
		var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
		DateOnly Today(DateTime now) => new HrSchoolTime(new DateTimeOffset(now), zone).Today;
		Should.Throw<Volo.Abp.BusinessException>(() =>
			TakeAttendanceDateParser.ParseNonFutureDate("14-12-2026", Today(midnight.AddSeconds(-1))))
			.Code.ShouldBe(HRErrorCodes.TakeAttendanceFutureDateNotAllowed);
		TakeAttendanceDateParser.ParseNonFutureDate("14-12-2026", Today(midnight)).ShouldBe(new DateTime(2026, 12, 14));
		TakeAttendanceDateParser.ParseNonFutureDate("2026-12-14", Today(midnight.ToLocalTime())).ShouldBe(new DateTime(2026, 12, 14));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Future_Attendance_Lock()
	{
		var response = await Client.PostAsync($"{BaseUrl}/day/lock?attendanceDate=2099-02-10", null);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await response.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.TakeAttendanceFutureDateNotAllowed);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Lock_And_Unlock_Day_Without_EducationMediumStageId()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		const string url = $"{BaseUrl}/day/lock?attendanceDate=11-04-2026";
		foreach (var locked in new[] { true, true, false, false })
		{
			using var response = locked ? await Client.PostAsync(url, null) : await Client.DeleteAsync(url);
			response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
			var day = await Client.GetFromJsonAsync<TakeAttendanceDayResponse>(
				$"{BaseUrl}/day?attendanceDate=11-04-2026", JsonOptions);
			day!.IsDayLocked.ShouldBe(locked);
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task SaveDay_Should_Not_Require_EducationMediumStageId_In_Request()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = SeededAttendanceCalendar.WorkingDay;
		var employee = await CreateActiveEmployeeAsync($"WithoutStage{Guid.NewGuid():N}", date.AddDays(-10).ToDateTime(TimeOnly.MinValue));
		await AssignCaptureModePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualStatus);
		using var response = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", new
		{
			attendanceDate = date.ToString("yyyy-MM-dd"),
			entries = new[] { new { employeeId = employee.Id, statusWire = "PRESENT" } }
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var attendance = await GetAttendanceAsync(employee.Id, date);
		attendance.StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
		attendance.Source.ShouldBe(AttendanceRecordSource.Manual);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task SaveDay_Should_Reject_Unassigned_Employee_For_Scoped_User()
	{
		var attendanceDate = new DateOnly(2026, 4, 11);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(
			Client,
			$"ScopedUnassigned{Guid.NewGuid():N}",
			dateOfJoining: attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(-10));
		await ClearEmployeeOrganizationAssignmentsAsync(employee.Id);

		var scopedUserId = Guid.NewGuid();
		await EnsureUserHasStageScopeAsync(scopedUserId, EmployeeTestHelper.DefaultMediumStageId);
		using var scopedClient = CreateClientAs(scopedUserId);

		var response = await scopedClient.PostAsJsonAsync($"{BaseUrl}/day/save", new TakeAttendanceSaveInput
		{
			AttendanceDate = attendanceDate.ToString("dd-MM-yyyy"),
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = employee.Id,
					StatusWire = "PRESENT",
					InTime = "09:00",
					OutTime = "17:00",
					Remarks = "Scoped save should not infer missing organization assignment"
				}
			]
		}, JsonOptions);

		var body = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, body);
		body.ShouldContain(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task SaveDay_Should_Reject_Invalid_StatusWire()
	{
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "AttendanceWire");
		var request = new TakeAttendanceSaveInput
		{
			AttendanceDate = DateTime.UtcNow.ToString("dd-MM-yyyy"),
			Entries =
			[
				new TakeAttendanceSaveEntryDto
				{
					EmployeeId = employeeId,
					StatusWire = "Pending"
				}
			]
		};

		var response = await Client.PostAsJsonAsync($"{BaseUrl}/day/save", request, JsonOptions);
		await response.ShouldRejectAsync("HR:Attendance:020308");

		var payload = await response.Content.ReadAsStringAsync();
		using var doc = JsonDocument.Parse(payload);
		doc.RootElement.GetProperty("status").GetInt32().ShouldBe(400);
		doc.RootElement.GetProperty("title").GetString().ShouldNotBeNullOrWhiteSpace();
	}

	private async Task<PersonalInfoResponse> CreateActiveEmployeeAsync(string name, DateTime dateOfJoining)
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, name, dateOfJoining: dateOfJoining);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		return employee;
	}

	private async Task AssertAttendanceStageAsync(Guid employeeId, DateOnly attendanceDate, Guid expectedStageId)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var attendanceRepository = scope.ServiceProvider.GetRequiredService<IRepository<EmployeeAttendance, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var query = await attendanceRepository.GetQueryableAsync();
			var attendance = query.Single(x =>
				x.EmployeeId == employeeId &&
				x.AttendanceDate == attendanceDate);
			attendance.EducationMediumStageId.ShouldBe(expectedStageId);
			await uow.CompleteAsync();
		}
	}

	private async Task AssertAttendanceAvailabilityAsync(Guid employeeId, DateOnly attendanceDate)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var availabilityRepository =
			scope.ServiceProvider.GetRequiredService<IRepository<TeacherAvailability, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var availabilityDate = DateTime.SpecifyKind(
			attendanceDate.ToDateTime(TimeOnly.MinValue),
			DateTimeKind.Utc);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var rows = await availabilityRepository.GetListAsync(x =>
				x.TeacherId == employeeId &&
				x.AvailabilityDate == availabilityDate &&
				x.SourceType == TeacherAvailabilitySource.Attendance &&
				!x.IsCancelled);

			var availability = rows.ShouldHaveSingleItem();
			availability.AffectedLectureCount.ShouldBe(0);
			await uow.CompleteAsync();
		}
	}

	private async Task EnsureUserHasStageScopeAsync(Guid userId, Guid stageId)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var scopeRepository = scope.ServiceProvider.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
		var userScopeService = scope.ServiceProvider.GetRequiredService<IUserScopeService>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			await scopeRepository.InsertAsync(
				new UserScopeAssignment(
					Guid.NewGuid(),
					tenantId,
					userId: userId,
					educationMediumStageId: stageId,
					description: "API regression test stage HR scope"),
				autoSave: false);
			await userScopeService.InvalidateUserScopeCacheAsync(userId);
			await uow.CompleteAsync();
		}
	}

	private async Task AssignCaptureModePolicyAsync(
		Guid employeeId,
		DateOnly effectiveDate,
		AttendanceCaptureMode captureMode)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var academicYearRepository = scope.ServiceProvider.GetRequiredService<IAcademicYearRepository>();
		var attendancePolicyRepository = scope.ServiceProvider.GetRequiredService<IRepository<AttendancePolicy, Guid>>();
		var payrollPolicyRepository = scope.ServiceProvider.GetRequiredService<IRepository<PayrollPolicy, Guid>>();
		var leavePolicyRepository = scope.ServiceProvider.GetRequiredService<IRepository<LeavePolicy, Guid>>();
		var assignmentRepository = scope.ServiceProvider.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>();
		var guidGenerator = scope.ServiceProvider.GetRequiredService<IGuidGenerator>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var targetDate = effectiveDate.ToDateTime(TimeOnly.MinValue);
			var academicYearQuery = await academicYearRepository.GetQueryableAsync();
			var academicYear = academicYearQuery.Single(x => x.StartDate <= targetDate && x.EndDate >= targetDate);
			var attendanceQuery = await attendancePolicyRepository.GetQueryableAsync();
			var defaultAttendance = attendanceQuery.Single(x =>
				x.AcademicYearId == academicYear.Id &&
				x.IsDefault &&
				x.Status == HrPolicyStatus.Active);
			var payrollQuery = await payrollPolicyRepository.GetQueryableAsync();
			var defaultPayroll = payrollQuery.Single(x =>
				x.AcademicYearId == academicYear.Id &&
				x.IsDefault &&
				x.Status == HrPolicyStatus.Active);
			var leavePolicyId = await EnsureActiveDefaultLeavePolicyAsync(
				tenantId,
				academicYear.Id,
				academicYear.StartDate,
				academicYear.EndDate,
				leavePolicyRepository,
				guidGenerator);
			var policy = new AttendancePolicy(
				Guid.NewGuid(),
				tenantId,
				academicYear.Id,
				defaultAttendance.WorkCalendarPolicyId,
				$"Test {captureMode} {Guid.NewGuid():N}",
				HrPolicyStatus.Active,
				false,
				captureMode,
				75,
				50,
				0,
				AttendanceMissingPunchBehavior.RequiresReview,
				true,
				0,
				0,
				AttendancePenaltyType.None,
				0,
				false,
				0,
				false,
				null,
				null,
				AttendanceHolidayWorkBehavior.CompOff,
				true);
			await attendancePolicyRepository.InsertAsync(policy, autoSave: false);
			await assignmentRepository.InsertAsync(new HrPolicyAssignment(
				Guid.NewGuid(),
				tenantId,
				academicYear.Id,
				HrPolicyAssignmentTargetType.Employee,
				employeeId.ToString("D"),
				null,
				policy.Id,
				defaultPayroll.Id,
				leavePolicyId,
				targetDate.Date,
				null,
				true,
				priority: 100,
				assignmentReason: "Capture mode regression test"), autoSave: false);
			await uow.CompleteAsync();
		}
	}

	private async Task<(Guid PolicyId, Guid AcademicYearId)> AssignArchivableAttendancePolicyAsync(
		Guid employeeId,
		DateOnly effectiveDate)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var academicYearRepository = scope.ServiceProvider.GetRequiredService<IAcademicYearRepository>();
		var attendancePolicyRepository = scope.ServiceProvider.GetRequiredService<IRepository<AttendancePolicy, Guid>>();
		var payrollPolicyRepository = scope.ServiceProvider.GetRequiredService<IRepository<PayrollPolicy, Guid>>();
		var leavePolicyRepository = scope.ServiceProvider.GetRequiredService<IRepository<LeavePolicy, Guid>>();
		var assignmentRepository = scope.ServiceProvider.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>();
		var guidGenerator = scope.ServiceProvider.GetRequiredService<IGuidGenerator>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var targetDate = effectiveDate.ToDateTime(TimeOnly.MinValue);
			var academicYearQuery = await academicYearRepository.GetQueryableAsync();
			var academicYear = academicYearQuery.Single(x => x.StartDate <= targetDate && x.EndDate >= targetDate);
			var attendanceQuery = await attendancePolicyRepository.GetQueryableAsync();
			var defaultAttendance = attendanceQuery.Single(x =>
				x.AcademicYearId == academicYear.Id &&
				x.IsDefault &&
				x.Status == HrPolicyStatus.Active);
			var payrollQuery = await payrollPolicyRepository.GetQueryableAsync();
			var defaultPayroll = payrollQuery.Single(x =>
				x.AcademicYearId == academicYear.Id &&
				x.IsDefault &&
				x.Status == HrPolicyStatus.Active);
			var leavePolicyId = await EnsureActiveDefaultLeavePolicyAsync(
				tenantId,
				academicYear.Id,
				academicYear.StartDate,
				academicYear.EndDate,
				leavePolicyRepository,
				guidGenerator);
			var policy = new AttendancePolicy(
				Guid.NewGuid(),
				tenantId,
				academicYear.Id,
				defaultAttendance.WorkCalendarPolicyId,
				$"Archive fallback {Guid.NewGuid():N}",
				HrPolicyStatus.Active,
				false,
				AttendanceCaptureMode.ManualStatus,
				75,
				50,
				0,
				AttendanceMissingPunchBehavior.RequiresReview,
				true,
				0,
				0,
				AttendancePenaltyType.None,
				0,
				false,
				0,
				false,
				null,
				null,
				AttendanceHolidayWorkBehavior.CompOff,
				true);
			await attendancePolicyRepository.InsertAsync(policy, autoSave: false);
			await assignmentRepository.InsertAsync(new HrPolicyAssignment(
				Guid.NewGuid(),
				tenantId,
				academicYear.Id,
				HrPolicyAssignmentTargetType.Employee,
				employeeId.ToString("D"),
				null,
				policy.Id,
				defaultPayroll.Id,
				leavePolicyId,
				targetDate.Date,
				null,
				true,
				priority: 100,
				assignmentReason: "Archived attendance policy API regression test"), autoSave: false);
			await uow.CompleteAsync();
			return (policy.Id, academicYear.Id);
		}
	}

	private static async Task<Guid> EnsureActiveDefaultLeavePolicyAsync(
		Guid tenantId,
		Guid academicYearId,
		DateTime effectiveFrom,
		DateTime effectiveTo,
		IRepository<LeavePolicy, Guid> leavePolicyRepository,
		IGuidGenerator guidGenerator)
	{
		var leavePolicyQuery = await leavePolicyRepository.GetQueryableAsync();
		var existing = leavePolicyQuery.FirstOrDefault(x =>
			x.AcademicYearId == academicYearId &&
			x.IsActive &&
			x.IsDefault &&
			x.Status == HrPolicyStatus.Active);
		if (existing != null)
		{
			return existing.Id;
		}

		var suffix = Guid.NewGuid().ToString("N")[..12];
		var leavePolicy = new LeavePolicy(
			guidGenerator.Create(),
			tenantId,
			academicYearId,
			$"AP Policy {suffix}",
			effectiveFrom,
			effectiveTo,
			HrPolicyStatus.Active,
			isDefault: true);
		var leavePolicyRule = new LeavePolicyRule(
			guidGenerator.Create(),
			tenantId,
			leavePolicy.Id,
			LeavePaidType.Paid,
			LeaveEntitlementMode.Limited,
			LeaveAccrualPolicyType.Yearly,
			12,
			carryForward: false,
			carryForwardLimit: null,
			encashable: false,
			encashmentTiming: null,
			requiresApproval: true,
			minNoticeDays: 0,
			maxDaysPerRequest: 30,
			allowHalfDay: true,
			attachmentRequiredAfterDays: null,
			allowNegativeBalance: false);
		var unpaidRule = new LeavePolicyRule(
			guidGenerator.Create(),
			tenantId,
			leavePolicy.Id,
			LeavePaidType.Unpaid,
			LeaveEntitlementMode.Unlimited,
			LeaveAccrualPolicyType.Yearly,
			null,
			carryForward: false,
			carryForwardLimit: null,
			encashable: false,
			encashmentTiming: null,
			requiresApproval: true,
			minNoticeDays: 0,
			maxDaysPerRequest: 30,
			allowHalfDay: true,
			attachmentRequiredAfterDays: null,
			allowNegativeBalance: true);
		leavePolicy.ReplaceRules([leavePolicyRule, unpaidRule]);
		await leavePolicyRepository.InsertAsync(leavePolicy, autoSave: false);
		return leavePolicy.Id;
	}

	private async Task<Guid> InsertLeaveForAttendanceAsync(
		Guid employeeId,
		DateOnly startDate,
		DateOnly endDate,
		EmployeeLeaveStatusType status,
		bool halfDay = false)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var guidGenerator = scope.ServiceProvider.GetRequiredService<IGuidGenerator>();
		var academicYearRepository = scope.ServiceProvider.GetRequiredService<IAcademicYearRepository>();
		var leavePolicyRepository = scope.ServiceProvider.GetRequiredService<IRepository<LeavePolicy, Guid>>();
		var leaveRepository = scope.ServiceProvider.GetRequiredService<IEmployeeLeaveRepository>();
		var leaveManager = scope.ServiceProvider.GetRequiredService<EmployeeLeaveManager>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var startDateTime = startDate.ToDateTime(TimeOnly.MinValue);
			var academicYearQuery = await academicYearRepository.GetQueryableAsync();
			var academicYear = academicYearQuery.Single(x => x.StartDate <= startDateTime && x.EndDate >= startDateTime);
			var suffix = Guid.NewGuid().ToString("N")[..12];
			var leavePolicy = new LeavePolicy(
				guidGenerator.Create(),
				tenantId,
				academicYear.Id,
				$"AL Policy {suffix}",
				academicYear.StartDate,
				academicYear.EndDate,
				HrPolicyStatus.Active);
			var leavePolicyRule = new LeavePolicyRule(
				guidGenerator.Create(),
				tenantId,
				leavePolicy.Id,
				LeavePaidType.Paid,
				LeaveEntitlementMode.Limited,
				LeaveAccrualPolicyType.Yearly,
				12,
				carryForward: false,
				carryForwardLimit: null,
				encashable: false,
				encashmentTiming: null,
				requiresApproval: true,
				minNoticeDays: 0,
				maxDaysPerRequest: 30,
				allowHalfDay: true,
				attachmentRequiredAfterDays: null,
				allowNegativeBalance: false);
			var unpaidRule = new LeavePolicyRule(
				guidGenerator.Create(),
				tenantId,
				leavePolicy.Id,
				LeavePaidType.Unpaid,
				LeaveEntitlementMode.Unlimited,
				LeaveAccrualPolicyType.Yearly,
				null,
				carryForward: false,
				carryForwardLimit: null,
				encashable: false,
				encashmentTiming: null,
				requiresApproval: true,
				minNoticeDays: 0,
				maxDaysPerRequest: 30,
				allowHalfDay: true,
				attachmentRequiredAfterDays: null,
				allowNegativeBalance: true);
			leavePolicy.ReplaceRules([leavePolicyRule, unpaidRule]);
			await leavePolicyRepository.InsertAsync(leavePolicy, autoSave: false);

			var start = new DateTimeOffset(startDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
			var end = new DateTimeOffset(endDate.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
			var leave = EmployeeLeave.Create(
				guidGenerator.Create(),
				tenantId,
				employeeId,
				leavePolicy.Id,
				leavePolicyRule.Id,
				LeavePaidType.Paid,
				start,
				end,
				"Attendance approved leave overlay test",
				halfDay);
			var existingLeaves = await leaveRepository.GetListAsync();
			var nextPublicId = (existingLeaves.Select(x => (int?)x.PublicId).Max() ?? 0) + 1;
			typeof(EmployeeLeave)
				.GetProperty(nameof(EmployeeLeave.PublicId))!
				.SetValue(leave, nextPublicId);

			await leaveRepository.InsertAsync(leave, autoSave: false);
			if (status == EmployeeLeaveStatusType.Approved)
			{
				await leaveManager.ApproveAsync(leave, LeavePaidType.Paid, halfDay ? 0.5m : 1m);
			}
			else if (status == EmployeeLeaveStatusType.Cancelled)
			{
				await leaveManager.CancelAsync(leave);
			}
			else if (status != EmployeeLeaveStatusType.Pending)
			{
				await leaveManager.UpdateLeaveRequestStatusAsync(
					leave,
					status,
					status == EmployeeLeaveStatusType.Rejected ? "Rejected" : null);
			}

			await uow.CompleteAsync();
			return leave.Id;
		}
	}

	private async Task InsertAttendanceForTestAsync(
		Guid employeeId,
		DateOnly attendanceDate,
		EmployeeAttendanceStatusType status,
		string? remarks = null)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var attendanceRepository = scope.ServiceProvider.GetRequiredService<IRepository<EmployeeAttendance, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			await attendanceRepository.InsertAsync(new EmployeeAttendance
			{
				TenantId = tenantId,
				EmployeeId = employeeId,
				AttendanceDate = attendanceDate,
				StatusType = status,
				Source = AttendanceRecordSource.Manual,
				Remarks = remarks
			}, autoSave: false);
			await uow.CompleteAsync();
		}
	}
}
