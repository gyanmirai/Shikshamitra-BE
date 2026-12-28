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
	public async Task Teacher_trend_and_report_link_count_only_assigned_divisions()
	{
		var teacherId = await SeedUserAsync();
		var adminId = await SeedAdminAsync();
		var date = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-2), DateTimeKind.Unspecified);
		var schoolDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		DashboardAcademicPath path = null!;
		Guid unassignedDivision = default;
		await WithTenantAsync(async services =>
		{
			using var identity = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
				new Claim(AbpClaimTypes.UserId, adminId.ToString()), new Claim(AbpClaimTypes.Role, "Admin")
			], "Test")));
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
			path = await CreateDashboardAcademicPathAsync(services, date);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(path.YearId);
			var calendar = new AcademicCalendar(Guid.NewGuid(), tenant, path.MediumId, path.YearId, "Teacher trend", year.StartDate, year.EndDate, isDefault: true);
			calendar.Publish(adminId);
			await services.GetRequiredService<IRepository<AcademicCalendar, Guid>>().InsertAsync(calendar, true);
			await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertAsync(
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, date, DayType.WorkingDay, "Working day"), true);
			await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertAsync(
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, date.AddDays(1), DayType.WorkingDay, "Unsubmitted working day"), true);

			var first = (await CreateDashboardDivisionAsync(services, path.StandardId, "First assigned")).Id;
			var second = (await CreateDashboardDivisionAsync(services, path.StandardId, "Second assigned")).Id;
			unassignedDivision = (await CreateDashboardDivisionAsync(services, path.StandardId, "Not assigned")).Id;
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>()
				.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenant, userId: teacherId), true);
			await AddDashboardTeacherAssignmentsAsync(services, teacherId, path, first, second);

			var manager = services.GetRequiredService<AttendanceManager>();
			var policy = await services.GetRequiredService<AttendancePolicyResolver>().ResolveAsync(path.YearId, date);
			var policyJson = JsonSerializer.Serialize(policy.Options);
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			async Task SubmitAsync(Guid division, AttendanceStatus status)
			{
				var item = await SeedCaseAsync(services, adminId, division, path);
				var enrollment = await enrollments.GetAsync(item.StudentEnrollmentId!.Value);
				enrollment.ConfirmAttendanceStart(date);
				await enrollments.UpdateAsync(enrollment, true);
				var header = await manager.GetOrCreateAttendanceDayAsync(path.YearId, path.StandardId, division, date);
				await manager.MarkAttendanceAsync(header.Id, [new()
				{
					StudentId = enrollment.StudentId, EnrollmentId = enrollment.Id, Date = date, Status = status,
					PolicyJson = policyJson, PresentCredit = status == AttendanceStatus.Present ? 1d : 0d
				}]);
				header.SaveRevision(Guid.NewGuid(), "submit", true, "teacher-trend-test", policyJson);
				await services.GetRequiredService<IAttendanceDayRepository>().UpdateAsync(header, true);
			}
			await SubmitAsync(first, AttendanceStatus.Present);
			await SubmitAsync(second, AttendanceStatus.Absent);
			await SubmitAsync(unassignedDivision, AttendanceStatus.Absent);
		});

		using var teacher = AdminClient(teacherId, P.Attendance_Reports.View, ShikshaMitraSubModulePermissions.Attendance);
		var trendUrl = $"{Root}/teacher/trend?academicYearId={path.YearId:D}&from={schoolDate}&to={schoolDate}";
		var trendResponse = await teacher.GetAsync(trendUrl);
		trendResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await trendResponse.Content.ReadAsStringAsync());
		var trend = (await trendResponse.Content.ReadFromJsonAsync<StudentTeacherDashboardTrendDto>(JsonOptions))!;
		trend.Points.ShouldBe([new(DateOnly.FromDateTime(date), 50d)]);
		trend.BelowTargetCount.ShouldBe(1);
		trend.BelowTargetHref.ShouldBeNull();
		var owningUrl = $"/api/students/attendance/register?academicYearId={path.YearId:D}&startDate={schoolDate}&endDate={schoolDate}&belowTargetOnly=true";
		var scopedReport = await teacher.GetFromJsonAsync<AttendanceRegisterDto>(owningUrl + "&assignedClassesOnly=true", JsonOptions);
		scopedReport!.TotalCount.ShouldBe(trend.BelowTargetCount);
		var broadReport = await teacher.GetFromJsonAsync<AttendanceRegisterDto>(owningUrl, JsonOptions);
		broadReport!.TotalCount.ShouldBe(2);
		var nextDay = date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		var incompleteReport = await teacher.GetFromJsonAsync<AttendanceRegisterDto>(owningUrl.Replace($"endDate={schoolDate}", $"endDate={nextDay}") + "&assignedClassesOnly=true", JsonOptions);
		incompleteReport!.TotalCount.ShouldBe(1);
		incompleteReport.Rows.Single().IsProvisional.ShouldBeTrue();
		incompleteReport.Rows.Single().MissingDays.ShouldBe(1);
		(await teacher.GetAsync(trendUrl + $"&divisionId={unassignedDivision:D}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}
}
