using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Attendance.Settings;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Principal_attendance_insights_use_scoped_submitted_dates_and_exact_report_links()
	{
		var adminId = await SeedAdminAsync();
		var principalId = await SeedUserAsync();
		var start = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-5), DateTimeKind.Unspecified);
		DashboardAcademicPath path = null!;
		Guid divisionId = default, outsideDivisionId = default, studentId = default;
		await WithTenantAsync(async services =>
		{
			using var identity = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
				new Claim(AbpClaimTypes.UserId, adminId.ToString()), new Claim(AbpClaimTypes.Role, "Admin")
			], "Test")));
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
			path = await CreateDashboardAcademicPathAsync(services, start);
			divisionId = (await CreateDashboardDivisionAsync(services, path.StandardId, "A")).Id;
			outsideDivisionId = (await CreateDashboardDivisionAsync(services, path.StandardId, "B")).Id;
			var roles = services.GetRequiredService<IdentityRoleManager>();
			if (!await roles.RoleExistsAsync("Principal")) (await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "Principal", tenant))).Succeeded.ShouldBeTrue();
			var users = services.GetRequiredService<IdentityUserManager>();
			(await users.AddToRoleAsync(await users.GetByIdAsync(principalId), "Principal")).Succeeded.ShouldBeTrue();
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenant,
				userId: principalId, academicYearId: path.YearId, educationBoardId: path.BoardId, educationMediumId: path.MediumId,
				educationMediumStageId: path.StageId, standardId: path.StandardId, divisionId: divisionId), true);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(path.YearId);
			var calendar = new AcademicCalendar(Guid.NewGuid(), tenant, path.MediumId, path.YearId, "Principal insights", year.StartDate, year.EndDate, isDefault: true);
			calendar.Publish(adminId);
			await services.GetRequiredService<IRepository<AcademicCalendar, Guid>>().InsertAsync(calendar, true);
			await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertManyAsync(Enumerable.Range(0, 4)
				.Select(offset => new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, start.AddDays(offset), DayType.WorkingDay, "Working day")).ToList(), true);
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			var manager = services.GetRequiredService<AttendanceManager>();
			var policy = await services.GetRequiredService<AttendancePolicyResolver>().ResolveAsync(path.YearId, start);
			var policyJson = JsonSerializer.Serialize(policy.Options);
			foreach (var division in new[] { divisionId, outsideDivisionId })
			{
				var item = await SeedCaseAsync(services, adminId, division, path);
				var enrollment = await enrollments.GetAsync(item.StudentEnrollmentId!.Value);
				enrollment.ConfirmAttendanceStart(start);
				await enrollments.UpdateAsync(enrollment, true);
				if (division == divisionId) studentId = enrollment.StudentId;
				for (var offset = 0; offset < 3; offset++)
				{
					var date = start.AddDays(offset);
					var header = await manager.GetOrCreateAttendanceDayAsync(path.YearId, path.StandardId, division, date);
					await manager.MarkAttendanceAsync(header.Id, [new() { StudentId = enrollment.StudentId, EnrollmentId = enrollment.Id,
						Date = date, Status = AttendanceStatus.Absent, PresentCredit = 0, PolicyJson = policyJson }]);
					header.SaveRevision(Guid.NewGuid(), "submit", true, "principal-insights-fixture", policyJson);
					await services.GetRequiredService<IAttendanceDayRepository>().UpdateAsync(header, true);
				}
			}
		});
		string Day(int offset) => start.AddDays(offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		var grants = new[] { P.Attendance_Reports.View, ShikshaMitraSubModulePermissions.Attendance,
			ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard };
		using var principal = AdminClient(principalId, grants);
		var scope = $"academicYearId={path.YearId:D}&boardId={path.BoardId:D}&mediumId={path.MediumId:D}&standardId={path.StandardId:D}";
		var insightUrl = $"{Root}/principal/attendance-insights?{scope}&from={Day(0)}&schoolDate={Day(2)}";
		var response = await principal.GetAsync(insightUrl);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var data = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		data.GetProperty("lowAttendanceClassCount").GetInt32().ShouldBe(1);
		data.GetProperty("repeatedAbsenceStudentCount").GetInt32().ShouldBe(1);
		var row = data.GetProperty("lowAttendanceClasses")[0];
		row.GetProperty("divisionId").GetGuid().ShouldBe(divisionId);
		row.GetProperty("coverage").GetDouble().ShouldBe(100d);
		row.GetProperty("attendanceRate").GetDouble().ShouldBe(0d);
		row.GetProperty("href").GetString()!.ShouldContain($"division={divisionId:D}");
		var absent = data.GetProperty("repeatedAbsences")[0];
		absent.GetProperty("studentId").GetGuid().ShouldBe(studentId);
		absent.GetProperty("consecutiveDays").GetInt32().ShouldBe(3);
		absent.GetProperty("href").GetString()!.ShouldContain($"from={Day(0)}&to={Day(2)}");
		var analytics = await principal.GetFromJsonAsync<JsonElement>($"{Root}/admin/analytics/attendance?{scope}&from={Day(0)}&to={Day(2)}", JsonOptions);
		analytics.GetProperty("classes").EnumerateArray().Single().GetProperty("divisionId").GetGuid().ShouldBe(divisionId);
		var missing = await principal.GetFromJsonAsync<JsonElement>($"{Root}/principal/attendance-insights?{scope}&from={Day(0)}&schoolDate={Day(3)}", JsonOptions);
		missing.GetProperty("lowAttendanceClassCount").GetInt32().ShouldBe(0);
		missing.GetProperty("repeatedAbsenceStudentCount").GetInt32().ShouldBe(0);
		(await principal.GetAsync(insightUrl + $"&divisionId={outsideDivisionId:D}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var admin = AdminClient(adminId, grants);
		(await admin.GetAsync(insightUrl)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var denied = AdminClient(principalId, ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard,
			ShikshaMitraSubModulePermissions.Attendance);
		(await denied.GetAsync(insightUrl)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		await WithTenantAsync(async services =>
		{
			using var identity = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
				new Claim(AbpClaimTypes.UserId, adminId.ToString()), new Claim(AbpClaimTypes.Role, "Admin")
			], "Test")));
			var leaveType = await services.GetRequiredService<StudentLeaveTypeManager>().CreateAsync("Principal insights " + Guid.NewGuid().ToString("N")[..8], "#334455");
			await services.GetRequiredService<IStudentLeaveTypeRepository>().InsertAsync(leaveType, true);
			var student = await services.GetRequiredService<IStudentRepository>().GetAsync(studentId);
			var now = DateTimeOffset.UtcNow;
			var leave = await services.GetRequiredService<StudentLeaveManager>().CreateAsync(student, leaveType.Id, false,
				now, now.AddDays(1), "Approved after register submission", null, null, null);
			var policy = await services.GetRequiredService<AttendancePolicyResolver>().ResolveAsync(path.YearId, start);
			var zone = TimeZoneInfo.FindSystemTimeZoneById(policy.Options.SchoolTimeZone);
			var approvedDate = start.AddDays(1);
			var localMidnight = new DateTimeOffset(approvedDate, zone.GetUtcOffset(approvedDate));
			leave.UpdateLeaveRequest(leaveType.Id, false, localMidnight, localMidnight, "Historical fixture", null, null, null);
			leave.Approve();
			await services.GetRequiredService<IStudentLeaveRepository>().InsertAsync(leave, true);
		});
		var newLeave = await principal.GetFromJsonAsync<JsonElement>(insightUrl, JsonOptions);
		newLeave.GetProperty("repeatedAbsenceStudentCount").GetInt32().ShouldBe(0);
		await WithTenantAsync(services => PublishStrengthIdentityMaskAsync(services, path.YearId));
		var masked = await principal.GetFromJsonAsync<JsonElement>(insightUrl, JsonOptions);
		masked.GetProperty("repeatedAbsenceDetailsVisible").GetBoolean().ShouldBeFalse();
		masked.GetProperty("repeatedAbsenceStudentCount").GetInt32().ShouldBe(0);
		masked.GetProperty("repeatedAbsences").GetArrayLength().ShouldBe(0);
		masked.GetProperty("lowAttendanceClassCount").GetInt32().ShouldBe(1);
	}
}
