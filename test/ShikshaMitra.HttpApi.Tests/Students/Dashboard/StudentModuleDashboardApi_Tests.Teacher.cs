using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Common;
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
using Volo.Abp.Security.Claims;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Teacher_dashboard_uses_exact_assignments_and_the_selected_division()
	{
		var teacherId = await SeedUserAsync();
		var assigned = Guid.Empty;
		var empty = Guid.Empty;
		var submitted = Guid.Empty;
		var unassigned = Guid.Empty;
		var absentStudent = Guid.Empty;
		var yearId = Guid.Empty;
		var date = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-2), DateTimeKind.Unspecified);
		await WithTenantAsync(async services =>
		{
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
			var path = await CreateDashboardAcademicPathAsync(services, date);
			yearId = path.YearId;
			assigned = (await CreateDashboardDivisionAsync(services, path.StandardId, "Teacher assigned")).Id;
			empty = (await CreateDashboardDivisionAsync(services, path.StandardId, "Teacher empty")).Id;
			submitted = (await CreateDashboardDivisionAsync(services, path.StandardId, "Teacher submitted")).Id;
			unassigned = (await CreateDashboardDivisionAsync(services, path.StandardId, "Teacher unassigned")).Id;
			var assignedCase = await SeedCaseAsync(services, teacherId, assigned, path);
			var absentCase = await SeedCaseAsync(services, teacherId, submitted, path);
			var outsideCase = await SeedCaseAsync(services, teacherId, unassigned, path);
			absentStudent = absentCase.StudentId;
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			foreach (var caseId in new[] { assignedCase.StudentEnrollmentId!.Value, absentCase.StudentEnrollmentId!.Value })
			{
				var enrollment = await enrollments.GetAsync(caseId);
				enrollment.ConfirmAttendanceStart(date);
				await enrollments.UpdateAsync(enrollment, true);
			}
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(yearId);
			var calendar = new AcademicCalendar(Guid.NewGuid(), tenant, path.MediumId, yearId, "Teacher dashboard", year.StartDate, year.EndDate, isDefault: true);
			calendar.Publish(teacherId);
			await services.GetRequiredService<IRepository<AcademicCalendar, Guid>>().InsertAsync(calendar, true);
			await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertAsync(
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, date, DayType.WorkingDay, "School day"), true);
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), tenant, userId: teacherId), true);
			await AddDashboardTeacherAssignmentsAsync(services, teacherId, path, assigned, empty, submitted);
			using var identity = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
				new Claim(AbpClaimTypes.UserId, teacherId.ToString()), new Claim(AbpClaimTypes.Role, "Class Teacher")
			], "Test")));
			var manager = services.GetRequiredService<AttendanceManager>();
			var register = await manager.GetOrCreateAttendanceDayAsync(yearId, path.StandardId, submitted, date);
			var policy = await services.GetRequiredService<AttendancePolicyResolver>().ResolveAsync(yearId, date);
			var policyJson = JsonSerializer.Serialize(policy.Options);
			await manager.MarkAttendanceAsync(register.Id, [new() {
				StudentId = absentCase.StudentId, EnrollmentId = absentCase.StudentEnrollmentId!.Value,
				Date = date, Status = AttendanceStatus.Absent, PolicyJson = policyJson, PresentCredit = 0
			}]);
			register.SaveRevision(teacherId, "submit", true, "dashboard-fixture-roster", policyJson);
			await services.GetRequiredService<IAttendanceDayRepository>().UpdateAsync(register, true);
			var leaveType = await services.GetRequiredService<StudentLeaveTypeManager>()
				.CreateAsync("Teacher dashboard " + Guid.NewGuid().ToString("N")[..8], "#334455");
			await services.GetRequiredService<IStudentLeaveTypeRepository>().InsertAsync(leaveType, true);
			var leaveDate = DateTimeOffset.UtcNow.AddDays(2);
			foreach (var studentId in new[] { assignedCase.StudentId, outsideCase.StudentId })
			{
				var student = await services.GetRequiredService<IStudentRepository>().GetAsync(studentId);
				var leave = await services.GetRequiredService<StudentLeaveManager>()
					.CreateAsync(student, leaveType.Id, false, leaveDate, leaveDate, "Teacher dashboard fixture", null, null, null);
				await services.GetRequiredService<IStudentLeaveRepository>().InsertAsync(leave, true);
			}
		});

		using var teacher = Permissions(P.Dashboard.View, P.Attendance_MarkAttendance.View, P.Attendance_MarkAttendance.Add,
			P.Records_StudentList.View, P.Attendance_LeaveAndAbsent.View, ShikshaMitraSubModulePermissions.Attendance, ShikshaMitraSubModulePermissions.Records);
		teacher.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, teacherId.ToString());
		var url = $"{Root}/teacher?academicYearId={yearId}&date={date:yyyy-MM-dd}";
		var all = await teacher.GetFromJsonAsync<JsonElement>(url);
		all.GetProperty("classes").EnumerateArray().Select(row => row.GetProperty("divisionId").GetGuid()).Order().ShouldBe(new[] { assigned, empty, submitted }.Order());
		all.GetProperty("activeStudents").GetInt32().ShouldBe(2);
		all.GetProperty("pendingLeaveCount").GetInt64().ShouldBe(1);
		all.GetProperty("absentCount").GetInt32().ShouldBe(1);
		all.GetProperty("absences").EnumerateArray().Single().GetProperty("studentId").GetGuid().ShouldBe(absentStudent);
		var registers = all.GetProperty("registers").EnumerateArray().ToArray();
		var missing = registers.Single(row => row.GetProperty("divisionId").GetGuid() == assigned);
		missing.GetProperty("status").GetString().ShouldBe("missing");
		missing.GetProperty("canMark").GetBoolean().ShouldBeTrue();
		missing.GetProperty("href").GetString()!.ShouldContain($"division={assigned}");
		var assignedClass = all.GetProperty("classes").EnumerateArray().Single(row => row.GetProperty("divisionId").GetGuid() == assigned);
		assignedClass.GetProperty("boardName").GetString().ShouldBe("CBSE");
		assignedClass.GetProperty("mediumName").GetString().ShouldBe("Dashboard medium");
		assignedClass.GetProperty("pendingLeaveHref").GetString()!.ShouldContain($"division={assigned}");
		var owningLeaveList = await teacher.GetFromJsonAsync<JsonElement>(
			$"/api/students/attendance/leaves?academicYearId={yearId}&divisionId={assigned}&status=Pending");
		owningLeaveList.GetProperty("totalCount").GetInt64().ShouldBe(all.GetProperty("pendingLeaveCount").GetInt64());
		registers.Single(row => row.GetProperty("divisionId").GetGuid() == empty).GetProperty("status").GetString().ShouldBe("notScheduled");
		registers.Single(row => row.GetProperty("divisionId").GetGuid() == submitted).GetProperty("absent").GetInt32().ShouldBe(1);
		var narrowed = await teacher.GetFromJsonAsync<JsonElement>($"{url}&divisionId={empty}");
		narrowed.GetProperty("classes").GetArrayLength().ShouldBe(3);
		narrowed.GetProperty("registers").GetArrayLength().ShouldBe(1);
		narrowed.GetProperty("activeStudents").GetInt32().ShouldBe(0);
		narrowed.GetProperty("pendingLeaveCount").GetInt64().ShouldBe(0);
		(await teacher.GetAsync($"{url}&divisionId={unassigned}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		using var teacherWithoutDestinations = Permissions(P.Dashboard.View);
		teacherWithoutDestinations.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, teacherId.ToString());
		var hidden = await teacherWithoutDestinations.GetFromJsonAsync<JsonElement>(url);
		hidden.GetProperty("activeStudents").ValueKind.ShouldBe(JsonValueKind.Null);
		hidden.GetProperty("registers").ValueKind.ShouldBe(JsonValueKind.Null);
	}

	[Fact]
	public async Task Teacher_dashboard_requires_persisted_teacher_mode()
	{
		var adminId = await SeedAdminAsync();
		using var admin = AdminClient(adminId, P.Attendance_MarkAttendance.View, ShikshaMitraSubModulePermissions.Attendance);
		var url = $"{Root}/teacher?academicYearId={Factory.SeededAcademicYearId}";
		(await admin.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await admin.GetAsync($"{url}&preview=teacher")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await admin.GetAsync($"{Root}/teacher/trend?academicYearId={Factory.SeededAcademicYearId}&preview=teacher")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	private static async Task AddDashboardTeacherAssignmentsAsync(IServiceProvider services, Guid userId, DashboardAcademicPath path, params Guid[] divisionIds)
	{
		var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
		var roles = services.GetRequiredService<IdentityRoleManager>();
		if (!await roles.RoleExistsAsync("Class Teacher"))
			(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "Class Teacher", tenant))).Succeeded.ShouldBeTrue();
		var users = services.GetRequiredService<IdentityUserManager>();
		(await users.AddToRoleAsync(await users.GetByIdAsync(userId), "Class Teacher")).Succeeded.ShouldBeTrue();
		var employeeRole = new IdentityRole(Guid.NewGuid(), $"DashboardTeacher{Guid.NewGuid():N}", tenant);
		employeeRole.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
		employeeRole.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
		await services.GetRequiredService<IRepository<IdentityRole, Guid>>().InsertAsync(employeeRole, true);
		var identity = userId.ToByteArray();
		var pan = new string(identity.Take(5).Select(value => (char)('A' + value % 26)).ToArray()) +
			(BitConverter.ToUInt32(identity, 8) % 10000).ToString("D4") + "A";
		var aadhaar = "9" + (BitConverter.ToUInt64(identity, 0) % 100000000000).ToString("D11");
		var employee = await services.GetRequiredService<EmployeeManager>().CreateEmployeeAsync(userId, employeeRole.Id,
			"Dashboard", "Teacher", null, "Teacher", EmployeeStatusType.Active, null,
			panNo: pan, adharNo: aadhaar, employeeGroup: EmployeeGroupType.Teaching);
		await services.GetRequiredService<IRepository<Employee, Guid>>().InsertAsync(employee, true);
		var assignments = services.GetRequiredService<IRepository<ClassTeacher, Guid>>();
		foreach (var division in divisionIds)
			await assignments.InsertAsync(new ClassTeacher(Guid.NewGuid(), tenant, path.StandardId, division, employee.Id,
				path.MediumId, path.YearId, path.BoardId, path.MediumId, path.StageId), true);
	}
}
