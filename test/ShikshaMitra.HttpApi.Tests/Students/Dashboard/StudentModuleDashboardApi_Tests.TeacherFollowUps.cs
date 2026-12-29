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
using Volo.Abp.Security.Claims;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Teacher_follow_ups_count_only_assigned_verified_consecutive_absences()
	{
		var teacherId = await SeedUserAsync();
		var adminId = await SeedAdminAsync();
		var start = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-6), DateTimeKind.Unspecified);
		DashboardAcademicPath path = null!;
		Guid first = default, second = default, unassigned = default, absentId = default;
		await WithTenantAsync(async services =>
		{
			using var identity = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
				new Claim(AbpClaimTypes.UserId, adminId.ToString()), new Claim(AbpClaimTypes.Role, "Admin")
			], "Test")));
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
			path = await CreateDashboardAcademicPathAsync(services, start);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(path.YearId);
			var calendar = new AcademicCalendar(Guid.NewGuid(), tenant, path.MediumId, path.YearId, "Teacher follow-ups", year.StartDate, year.EndDate, isDefault: true);
			calendar.Publish(adminId);
			await services.GetRequiredService<IRepository<AcademicCalendar, Guid>>().InsertAsync(calendar, true);
			var calendarDays = services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>();
			await calendarDays.InsertManyAsync(Enumerable.Range(0, 4).Select(offset =>
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, start.AddDays(offset), DayType.WorkingDay, "Working day")).ToList(), true);
			first = (await CreateDashboardDivisionAsync(services, path.StandardId, "First assigned")).Id;
			second = (await CreateDashboardDivisionAsync(services, path.StandardId, "Second assigned")).Id;
			unassigned = (await CreateDashboardDivisionAsync(services, path.StandardId, "Not assigned")).Id;
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>()
				.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenant, userId: teacherId), true);
			await AddDashboardTeacherAssignmentsAsync(services, teacherId, path, first, second);

			var manager = services.GetRequiredService<AttendanceManager>();
			var policy = await services.GetRequiredService<AttendancePolicyResolver>().ResolveAsync(path.YearId, start);
			var policyJson = JsonSerializer.Serialize(policy.Options);
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			foreach (var division in new[] { first, second, unassigned })
			{
				var item = await SeedCaseAsync(services, adminId, division, path);
				var enrollment = await enrollments.GetAsync(item.StudentEnrollmentId!.Value);
				enrollment.ConfirmAttendanceStart(start);
				await enrollments.UpdateAsync(enrollment, true);
				if (division == first) absentId = enrollment.StudentId;
				for (var offset = 0; offset < 3; offset++)
				{
					var date = start.AddDays(offset);
					var header = await manager.GetOrCreateAttendanceDayAsync(path.YearId, path.StandardId, division, date);
					var status = division == second && offset == 1 ? AttendanceStatus.Present : AttendanceStatus.Absent;
					await manager.MarkAttendanceAsync(header.Id, [new() { StudentId = enrollment.StudentId, EnrollmentId = enrollment.Id,
						Date = date, Status = status, PresentCredit = status == AttendanceStatus.Present ? 1 : 0, PolicyJson = policyJson }]);
					header.SaveRevision(Guid.NewGuid(), "submit", true, "teacher-follow-ups-fixture", policyJson);
					await services.GetRequiredService<IAttendanceDayRepository>().UpdateAsync(header, true);
				}
			}
		});

		string Day(int offset) => start.AddDays(offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		var grants = new[] { P.Attendance_Reports.View, ShikshaMitraSubModulePermissions.Attendance };
		using var teacher = AdminClient(teacherId, grants);
		var url = $"{Root}/teacher/follow-ups?academicYearId={path.YearId:D}&from={Day(0)}&schoolDate={Day(2)}";
		var response = await teacher.GetAsync(url);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var result = (await response.Content.ReadFromJsonAsync<StudentTeacherDashboardFollowUpsDto>(JsonOptions))!;
		result.RepeatedAbsenceStudentCount.ShouldBe(1);
		result.RepeatedAbsenceDetailsVisible.ShouldBeTrue();
		var row = result.RepeatedAbsences.Single();
		row.StudentId.ShouldBe(absentId);
		row.DivisionId.ShouldBe(first);
		row.ConsecutiveDays.ShouldBe(3);
		row.Href.ShouldContain($"division={first:D}");
		row.Href.ShouldContain($"assignedOnly=1&from={Day(0)}&to={Day(2)}");
		result.ReportHref.ShouldNotBeNull();
		result.ReportHref.ShouldContain("assignedOnly=1");
		result.ReportHref.ShouldNotContain("division=");
		var filtered = await teacher.GetFromJsonAsync<StudentTeacherDashboardFollowUpsDto>(url + $"&divisionId={first:D}", JsonOptions);
		filtered!.RepeatedAbsenceStudentCount.ShouldBe(1);
		filtered.ReportHref!.ShouldContain($"division={first:D}");
		var other = await teacher.GetFromJsonAsync<StudentTeacherDashboardFollowUpsDto>(url + $"&divisionId={second:D}", JsonOptions);
		other!.RepeatedAbsenceStudentCount.ShouldBe(0);
		var missing = await teacher.GetFromJsonAsync<StudentTeacherDashboardFollowUpsDto>(url.Replace($"schoolDate={Day(2)}", $"schoolDate={Day(3)}"), JsonOptions);
		missing!.RepeatedAbsenceStudentCount.ShouldBe(0);
		(await teacher.GetAsync(url + $"&divisionId={unassigned:D}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var admin = AdminClient(adminId, grants);
		(await admin.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var denied = AdminClient(teacherId, ShikshaMitraSubModulePermissions.Attendance);
		(await denied.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		// Later approval must remove the absence from the streak even if it was previously submitted.
		await WithTenantAsync(async services =>
		{
			using var identity = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
				new Claim(AbpClaimTypes.UserId, adminId.ToString()), new Claim(AbpClaimTypes.Role, "Admin")
			], "Test")));
			var leaveType = await services.GetRequiredService<StudentLeaveTypeManager>()
				.CreateAsync("Teacher follow-ups " + Guid.NewGuid().ToString("N")[..8], "#334455");
			await services.GetRequiredService<IStudentLeaveTypeRepository>().InsertAsync(leaveType, true);
			var student = await services.GetRequiredService<IStudentRepository>().GetAsync(absentId);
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
		var approved = await teacher.GetFromJsonAsync<StudentTeacherDashboardFollowUpsDto>(url, JsonOptions);
		approved!.RepeatedAbsenceStudentCount.ShouldBe(0);

		await WithTenantAsync(services => PublishStrengthIdentityMaskAsync(services, path.YearId));
		var masked = await teacher.GetFromJsonAsync<StudentTeacherDashboardFollowUpsDto>(url, JsonOptions);
		masked!.RepeatedAbsenceDetailsVisible.ShouldBeFalse();
		masked.RepeatedAbsenceStudentCount.ShouldBe(0);
		masked.RepeatedAbsences.ShouldBeEmpty();
	}
}
