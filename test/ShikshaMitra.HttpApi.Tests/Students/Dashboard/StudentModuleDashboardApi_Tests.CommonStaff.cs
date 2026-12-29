using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Attendance.Settings;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Common_staff_counts_match_owning_lists_and_respect_destination_scope()
	{
		var staffId = await SeedUserAsync();
		var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
		var date = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-2), DateTimeKind.Unspecified);
		DashboardAcademicPath path = null!;
		Guid assigned = default, recordsOnly = default, outsideScope = default;
		await WithTenantAsync(async services =>
		{
			path = await CreateDashboardAcademicPathAsync(services, date);
			assigned = (await CreateDashboardDivisionAsync(services, path.StandardId, "Common A")).Id;
			recordsOnly = (await CreateDashboardDivisionAsync(services, path.StandardId, "Common B")).Id;
			outsideScope = (await CreateDashboardDivisionAsync(services, path.StandardId, "Common C")).Id;
			await GrantDashboardRoleAsync(services, staffId, "Vice Principal");
			var employeeRole = new IdentityRole(Guid.NewGuid(), $"CommonDashboard{Guid.NewGuid():N}", tenant);
			employeeRole.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
			employeeRole.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
			await services.GetRequiredService<IRepository<IdentityRole, Guid>>().InsertAsync(employeeRole, true);
			var employee = await AddDashboardReportingEmployeeAsync(services, staffId, employeeRole.Id, "Student office");
			var scopeRepository = services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
			foreach (var divisionId in new[] { assigned, recordsOnly })
				await scopeRepository.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenant, userId: staffId,
					academicYearId: path.YearId, educationBoardId: path.BoardId, educationMediumId: path.MediumId,
					educationMediumStageId: path.StageId, standardId: path.StandardId, divisionId: divisionId), true);
			await services.GetRequiredService<IRepository<ClassTeacher, Guid>>().InsertAsync(new ClassTeacher(Guid.NewGuid(),
				tenant, path.StandardId, assigned, employee.Id, path.MediumId, path.YearId, path.BoardId, path.MediumId, path.StageId), true);

			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(path.YearId);
			var calendar = new AcademicCalendar(Guid.NewGuid(), tenant, path.MediumId, path.YearId, "Common dashboard", year.StartDate, year.EndDate, isDefault: true);
			calendar.Publish(staffId);
			await services.GetRequiredService<IRepository<AcademicCalendar, Guid>>().InsertAsync(calendar, true);
			await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertAsync(
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, date, DayType.WorkingDay, "School day"), true);

			var leaveType = await services.GetRequiredService<StudentLeaveTypeManager>()
				.CreateAsync("Common dashboard " + Guid.NewGuid().ToString("N")[..8], "#334455");
			await services.GetRequiredService<IStudentLeaveTypeRepository>().InsertAsync(leaveType, true);
			foreach (var divisionId in new[] { assigned, recordsOnly, outsideScope })
			{
				var item = await SeedCaseAsync(services, staffId, divisionId, path);
				var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
				var enrollment = await enrollments.GetAsync(item.StudentEnrollmentId!.Value);
				enrollment.ConfirmAttendanceStart(date);
				await enrollments.UpdateAsync(enrollment, true);
				var student = await services.GetRequiredService<IStudentRepository>().GetAsync(item.StudentId);
				var leaveDate = new DateTimeOffset(DateTime.SpecifyKind(date.AddHours(6), DateTimeKind.Utc));
				var leave = await services.GetRequiredService<StudentLeaveManager>()
					.CreateAsync(student, leaveType.Id, false, leaveDate, leaveDate, "Staff dashboard fixture", null, null, null);
				await services.GetRequiredService<IStudentLeaveRepository>().InsertAsync(leave, true);
			}
		});

		var url = $"{Root}/staff?academicYearId={path.YearId}&date={date:yyyy-MM-dd}";
		using var staff = CommonDashboardClient(staffId, P.Attendance_MarkAttendance.View, P.Attendance_LeaveAndAbsent.View,
			P.Records_StudentList.View, P.Attendance_Reports.View, P.AdmissionInquiries.View, P.AdmissionApplications.View,
			P.StudentOnboarding.View, ShikshaMitraSubModulePermissions.Enrollment, ShikshaMitraSubModulePermissions.StudentOnboarding,
			ShikshaMitraSubModulePermissions.Attendance, ShikshaMitraSubModulePermissions.Records);
		(await staff.GetFromJsonAsync<JsonElement>($"{Root}/context")).GetProperty("isCommonStaff").GetBoolean().ShouldBeTrue();
		var all = await ReadCommonDashboardAsync(staff, url);
		all.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("divisionId").GetGuid()).Order()
			.ShouldBe(new[] { assigned, recordsOnly }.Order());
		all.GetProperty("activeStudents").GetInt32().ShouldBe(2);
		all.GetProperty("pendingLeave").GetInt64().ShouldBe(2);
		all.GetProperty("attendance").GetProperty("expected").GetInt32().ShouldBe(1);
		all.GetProperty("attendance").GetProperty("missing").GetInt32().ShouldBe(1);
		var unassigned = all.GetProperty("rows").EnumerateArray().Single(row => row.GetProperty("divisionId").GetGuid() == recordsOnly);
		unassigned.GetProperty("registerStatus").ValueKind.ShouldBe(JsonValueKind.Null);
		unassigned.GetProperty("registerHref").ValueKind.ShouldBe(JsonValueKind.Null);

		var filter = $"&boardId={path.BoardId}&mediumId={path.MediumId}&standardId={path.StandardId}&divisionId={assigned}";
		var narrowed = await ReadCommonDashboardAsync(staff, url + filter);
		var row = narrowed.GetProperty("rows").EnumerateArray().Single();
		row.GetProperty("divisionId").GetGuid().ShouldBe(assigned);
		row.GetProperty("registerStatus").GetString().ShouldBe("missing");
		var href = row.GetProperty("registerHref").GetString()!;
		href.ShouldContain($"date={date:yyyy-MM-dd}");
		href.ShouldContain($"division={assigned}");
		var roster = await staff.GetFromJsonAsync<JsonElement>($"/api/students/attendance/students?academicYearId={path.YearId}&standardId={path.StandardId}&divisionId={assigned}&date={date:yyyy-MM-dd}&includeCumulativeSummary=false");
		roster.GetProperty("isSubmitted").GetBoolean().ShouldBeFalse();
		roster.GetProperty("attendanceDayId").ValueKind.ShouldBe(JsonValueKind.Null);
		roster.GetProperty("totalStudents").GetInt32().ShouldBe(1);
		var directory = await staff.GetFromJsonAsync<JsonElement>($"/api/students/records/directory?academicYearId={path.YearId}{filter}&population=Active&activeEnrollmentOnly=true");
		var directoryTotal = directory.GetProperty("data").GetProperty("totalCount").GetInt32();
		narrowed.GetProperty("activeStudents").GetInt32().ShouldBe(directoryTotal);
		row.GetProperty("studentCount").GetInt32().ShouldBe(directoryTotal);
		narrowed.GetProperty("directoryHref").GetString()!.ShouldContain($"division={assigned}");
		var leaves = await staff.GetFromJsonAsync<JsonElement>($"/api/students/attendance/leaves?academicYearId={path.YearId}&boardId={path.BoardId}&educationMediumId={path.MediumId}&standardId={path.StandardId}&divisionId={assigned}&status=Pending");
		narrowed.GetProperty("pendingLeave").GetInt64().ShouldBe(leaves.GetProperty("totalCount").GetInt64());
		narrowed.GetProperty("leaveHref").GetString()!.ShouldContain($"division={assigned}");
		narrowed.GetProperty("classes").EnumerateArray().Single().GetProperty("students").GetInt32().ShouldBe(directoryTotal);
		var scopeQuery = $"academicYearId={path.YearId}{filter}";
		var queues = await staff.GetFromJsonAsync<JsonElement>($"{Root}/staff/tasks?{scopeQuery}&date={date:yyyy-MM-dd}");
		var counts = queues.GetProperty("queues").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetString()!, item => item.GetProperty("count").GetInt64());
		counts["registers-not-submitted"].ShouldBe(1);
		var registerList = await staff.GetFromJsonAsync<JsonElement>($"{Root}/staff/attendance-registers?{scopeQuery}&date={date:yyyy-MM-dd}&status=not-submitted");
		registerList.GetProperty("totalCount").GetInt64().ShouldBe(counts["registers-not-submitted"]);
		registerList.GetProperty("items").EnumerateArray().Single().GetProperty("divisionId").GetGuid().ShouldBe(assigned);
		counts["leave-requests"].ShouldBe(narrowed.GetProperty("pendingLeave").GetInt64());
		counts.ShouldNotContainKey("registers-review");
		foreach (var queue in counts)
		{
			var page = await staff.GetFromJsonAsync<JsonElement>($"{Root}/staff/tasks/{queue.Key}?{scopeQuery}&date={date:yyyy-MM-dd}");
			page.GetProperty("totalCount").GetInt64().ShouldBe(queue.Value);
		}
		var outsideRegisters = await staff.GetFromJsonAsync<JsonElement>($"{Root}/staff/tasks/registers-not-submitted?academicYearId={path.YearId}&divisionId={recordsOnly}&date={date:yyyy-MM-dd}");
		outsideRegisters.GetProperty("totalCount").GetInt64().ShouldBe(0);
		var range = $"&from={date:yyyy-MM-dd}&to={date:yyyy-MM-dd}";
		var analytics = await ReadCommonDashboardAsync(staff, url + filter + range + "&includeAdmissions=true");
		var snapshotQueues = new Dictionary<string, string> { ["openInquiries"] = "snapshot-open-inquiries", ["pipeline"] = "snapshot-pipeline", ["setup"] = "snapshot-setup" };
		foreach (var metric in analytics.GetProperty("admissions").GetProperty("metrics").EnumerateArray())
		{
			if (!snapshotQueues.TryGetValue(metric.GetProperty("id").GetString()!, out var queue)) continue;
			var preview = await staff.GetFromJsonAsync<JsonElement>($"{Root}/staff/tasks/{queue}?{scopeQuery}&date={date:yyyy-MM-dd}");
			preview.GetProperty("totalCount").GetInt64().ShouldBe(metric.GetProperty("value").GetInt64());
		}
		analytics.GetProperty("leaveAnalytics").GetProperty("pending").GetInt64().ShouldBe(1);
		analytics.GetProperty("leaveAnalytics").GetProperty("approved").GetInt64().ShouldBe(0);
		var leaveLink = analytics.GetProperty("leaveAnalytics").GetProperty("href").GetString()!;
		var leaveParameters = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri("http://localhost" + leaveLink).Query);
		var rangeLeaves = await staff.GetFromJsonAsync<JsonElement>($"/api/students/attendance/leaves/status-counts?academicYearId={path.YearId}&boardId={path.BoardId}&educationMediumId={path.MediumId}&standardId={path.StandardId}&divisionId={assigned}&startDate={Uri.EscapeDataString(leaveParameters["leaveStart"].ToString())}&endDate={Uri.EscapeDataString(leaveParameters["leaveEnd"].ToString())}");
		analytics.GetProperty("leaveAnalytics").GetProperty("pending").GetInt64().ShouldBe(rangeLeaves.GetProperty("pendingCount").GetInt64());
		var attendance = await staff.GetFromJsonAsync<JsonElement>($"{Root}/staff/analytics/attendance?{scopeQuery}{range}&groupBy=day");
		attendance.GetProperty("points").EnumerateArray().Single().GetProperty("expectedRegisters").GetInt32().ShouldBe(1);
		var activity = await staff.GetFromJsonAsync<JsonElement>($"{Root}/staff/activity?{scopeQuery}&from={date:yyyy-MM-dd}&to={DateTime.UtcNow:yyyy-MM-dd}&groupBy=day&includeWorkflows=true");
		activity.GetProperty("conversion").ValueKind.ShouldBe(JsonValueKind.Null);
		foreach (var metric in activity.GetProperty("milestones").EnumerateArray())
		{
			var page = await staff.GetFromJsonAsync<JsonElement>($"{Root}/staff/activity/{metric.GetProperty("id").GetString()}?{scopeQuery}&from={date:yyyy-MM-dd}&to={DateTime.UtcNow:yyyy-MM-dd}&groupBy=day");
			page.GetProperty("totalCount").GetInt32().ShouldBe(metric.GetProperty("value").GetInt32());
			activity.GetProperty("buckets").EnumerateArray().SelectMany(bucket => bucket.GetProperty("values").EnumerateArray())
				.Where(value => value.GetProperty("id").GetString() == metric.GetProperty("id").GetString()).Sum(value => value.GetProperty("value").GetInt32())
				.ShouldBe(metric.GetProperty("value").GetInt32());
		}
		(await staff.GetAsync($"{Root}/admin/tasks?{scopeQuery}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await staff.GetAsync($"{Root}/staff/tasks?academicYearId={path.YearId}&divisionId={outsideScope}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await staff.GetAsync($"{Root}/staff/activity/cohortFinalized?{scopeQuery}{range}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var classOnly = await ReadCommonDashboardAsync(staff, url + $"&standardId={path.StandardId}");
		var classLeaveHref = classOnly.GetProperty("leaveHref").GetString()!;
		classLeaveHref.ShouldContain($"board={path.BoardId}");
		classLeaveHref.ShouldContain($"medium={path.MediumId}");
		classLeaveHref.ShouldContain($"class={path.StandardId}");
		classOnly.GetProperty("pendingLeave").GetInt64().ShouldBe(2);

		using var limited = CommonDashboardClient(staffId, P.Records_StudentList.View,
			P.Attendance_MarkAttendance.View, ShikshaMitraSubModulePermissions.Records);
		var restricted = await ReadCommonDashboardAsync(limited, url);
		restricted.GetProperty("activeStudents").GetInt32().ShouldBe(2);
		restricted.GetProperty("attendance").ValueKind.ShouldBe(JsonValueKind.Null);
		restricted.GetProperty("pendingLeave").ValueKind.ShouldBe(JsonValueKind.Null);
		restricted.GetProperty("rows").EnumerateArray().ShouldAllBe(item => item.GetProperty("registerHref").ValueKind == JsonValueKind.Null);
		(await limited.GetAsync($"{Root}/staff/tasks/registers-not-submitted?{scopeQuery}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await limited.GetAsync($"{Root}/staff/attendance-registers?{scopeQuery}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await limited.GetAsync($"{Root}/staff/activity?{scopeQuery}{range}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await limited.GetAsync($"{Root}/staff/analytics/attendance?{scopeQuery}{range}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var tampered = await staff.GetAsync(url + $"&divisionId={outsideScope}");
		if (tampered.IsSuccessStatusCode)
			(await tampered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("rows").GetArrayLength().ShouldBe(0);
		else
			tampered.StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.BadRequest);
	}

	[Theory]
	[InlineData("Admin")]
	[InlineData("Principal")]
	[InlineData("Class Teacher")]
	[InlineData("HOD")]
	[InlineData("Parent")]
	public async Task Common_staff_endpoint_keeps_dedicated_and_portal_roles_separate(string role)
	{
		var userId = await SeedUserAsync();
		await WithTenantAsync(services => GrantDashboardRoleAsync(services, userId, role));
		using var client = CommonDashboardClient(userId, P.Records_StudentList.View, ShikshaMitraSubModulePermissions.Records);
		using var response = await client.GetAsync($"{Root}/staff?academicYearId={Factory.SeededAcademicYearId}");
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await client.GetAsync($"{Root}/staff/tasks?academicYearId={Factory.SeededAcademicYearId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	private HttpClient CommonDashboardClient(Guid userId, params string[] grants)
	{
		var client = Permissions([P.Dashboard.View, ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard, .. grants]);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, userId.ToString());
		return client;
	}

	private static async Task<JsonElement> ReadCommonDashboardAsync(HttpClient client, string url)
	{
		using var response = await client.GetAsync(url);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return await response.Content.ReadFromJsonAsync<JsonElement>();
	}

	private static async Task GrantDashboardRoleAsync(IServiceProvider services, Guid userId, string role)
	{
		var roles = services.GetRequiredService<IdentityRoleManager>();
		if (!await roles.RoleExistsAsync(role))
			(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), role, Guid.Parse(TestAuthHandler.TestTenantId)))).Succeeded.ShouldBeTrue();
		var users = services.GetRequiredService<IdentityUserManager>();
		(await users.AddToRoleAsync(await users.GetByIdAsync(userId), role)).Succeeded.ShouldBeTrue();
	}
}
