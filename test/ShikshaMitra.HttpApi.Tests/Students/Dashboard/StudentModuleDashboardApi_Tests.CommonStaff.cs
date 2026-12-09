using System;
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
				var leaveDate = DateTimeOffset.UtcNow.AddDays(2);
				var leave = await services.GetRequiredService<StudentLeaveManager>()
					.CreateAsync(student, leaveType.Id, false, leaveDate, leaveDate, "Staff dashboard fixture", null, null, null);
				await services.GetRequiredService<IStudentLeaveRepository>().InsertAsync(leave, true);
			}
		});

		var url = $"{Root}/staff?academicYearId={path.YearId}&date={date:yyyy-MM-dd}";
		using var staff = CommonDashboardClient(staffId, P.Attendance_MarkAttendance.View, P.Attendance_LeaveAndAbsent.View,
			P.Records_StudentList.View, ShikshaMitraSubModulePermissions.Attendance, ShikshaMitraSubModulePermissions.Records);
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
