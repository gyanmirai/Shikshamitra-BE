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
	public async Task Admin_attendance_analytics_weights_credits_and_keeps_missing_coverage_unavailable()
	{
		var adminId = await SeedAdminAsync();
		var ordinaryId = await SeedUserAsync();
		var date = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-2), DateTimeKind.Unspecified);
		DashboardAcademicPath path = null!;
		Guid firstDivision = default;
		await WithTenantAsync(async services =>
		{
			using var identity = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
				new Claim(AbpClaimTypes.UserId, adminId.ToString()), new Claim(AbpClaimTypes.Role, "Admin")
			], "Test")));
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
			path = await CreateDashboardAcademicPathAsync(services, date);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(path.YearId);
			var calendar = new AcademicCalendar(Guid.NewGuid(), tenant, path.MediumId, path.YearId, "Admin analytics", year.StartDate, year.EndDate, isDefault: true);
			calendar.Publish(adminId);
			await services.GetRequiredService<IRepository<AcademicCalendar, Guid>>().InsertAsync(calendar, true);
			await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertManyAsync([
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, date, DayType.WorkingDay, "Working day"),
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, date.AddDays(1), DayType.WorkingDay, "Missing attendance")
			], true);
			firstDivision = (await CreateDashboardDivisionAsync(services, path.StandardId, "First")).Id;
			var secondDivision = (await CreateDashboardDivisionAsync(services, path.StandardId, "Second")).Id;
			var manager = services.GetRequiredService<AttendanceManager>();
			var policy = await services.GetRequiredService<AttendancePolicyResolver>().ResolveAsync(path.YearId, date);
			var policyJson = JsonSerializer.Serialize(policy.Options);
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			async Task SubmitAsync(Guid division, params AttendanceStatus[] statuses)
			{
				var header = await manager.GetOrCreateAttendanceDayAsync(path.YearId, path.StandardId, division, date);
				var marks = new System.Collections.Generic.List<AttendanceManager.AttendanceEntryInput>();
				foreach (var status in statuses)
				{
					var item = await SeedCaseAsync(services, adminId, division, path);
					var enrollment = await enrollments.GetAsync(item.StudentEnrollmentId!.Value);
					enrollment.ConfirmAttendanceStart(date);
					await enrollments.UpdateAsync(enrollment, true);
					marks.Add(new() { StudentId = enrollment.StudentId, EnrollmentId = enrollment.Id, Date = date, Status = status,
						PolicyJson = policyJson, PresentCredit = status == AttendanceStatus.Present ? 1d : 0d });
				}
				await manager.MarkAttendanceAsync(header.Id, marks);
				header.SaveRevision(Guid.NewGuid(), "submit", true, "admin-analytics-test", policyJson);
				await services.GetRequiredService<IAttendanceDayRepository>().UpdateAsync(header, true);
			}
			await SubmitAsync(firstDivision, AttendanceStatus.Present, AttendanceStatus.Present, AttendanceStatus.Present);
			await SubmitAsync(secondDivision, AttendanceStatus.Absent);
		});

		var start = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		var end = date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		var url = $"{Root}/admin/analytics/attendance?academicYearId={path.YearId:D}&from={start}&to={end}&groupBy=day";
		var grants = new[] { P.Attendance_Reports.View, ShikshaMitraSubModulePermissions.Attendance,
			ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard };
		using var admin = AdminClient(adminId, grants);
		var response = await admin.GetAsync(url);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var data = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		var points = data.GetProperty("points").EnumerateArray().ToArray();
		points.Length.ShouldBe(2);
		points[0].GetProperty("attendanceRate").GetDouble().ShouldBe(75d);
		points[0].GetProperty("expectedRegisters").GetInt32().ShouldBe(2);
		points[0].GetProperty("submittedRegisters").GetInt32().ShouldBe(2);
		points[0].GetProperty("registerCompletion").GetDouble().ShouldBe(100d);
		using var registerClient = AdminClient(adminId, P.Attendance_MarkAttendance.View, P.Attendance_Reports.View,
			ShikshaMitraSubModulePermissions.Attendance, ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard);
		var current = await registerClient.GetFromJsonAsync<StudentModuleDashboardSectionDto>(
			$"{Root}/sections/attendance?academicYearId={path.YearId:D}&date={start}", JsonOptions);
		current!.AttendanceToday!.Expected.ShouldBe(points[0].GetProperty("expectedRegisters").GetInt32());
		current.AttendanceToday.Submitted.ShouldBe(points[0].GetProperty("submittedRegisters").GetInt32());
		var report = await registerClient.GetFromJsonAsync<AttendanceRegisterDto>(
			$"/api/students/attendance/register?academicYearId={path.YearId:D}&startDate={start}&endDate={start}", JsonOptions);
		Math.Round(report!.Rows.Sum(row => row.PresentCredit) * 100 / report.Rows.Sum(row => row.DenominatorDays), 2)
			.ShouldBe(points[0].GetProperty("attendanceRate").GetDouble());
		points[1].GetProperty("attendanceRate").ValueKind.ShouldBe(JsonValueKind.Null);
		points[1].GetProperty("expectedRegisters").GetInt32().ShouldBe(2);
		points[1].GetProperty("registerCompletion").GetDouble().ShouldBe(0d);
		var registerList = $"{Root}/attendance-registers?academicYearId={path.YearId:D}&date={end}";
		foreach (var (status, count) in new[] { ("admin-all", 2), ("pending", 2), ("not-submitted", 2),
			("submitted", 0), ("draft", 0), ("review", 0), ("missing", 2) })
		{
			var list = await registerClient.GetFromJsonAsync<JsonElement>(registerList + $"&status={status}", JsonOptions);
			list.GetProperty("totalCount").GetInt32().ShouldBe(count);
		}
		var pendingTasks = await registerClient.GetFromJsonAsync<JsonElement>(
			$"{Root}/admin/tasks/registers-pending?academicYearId={path.YearId:D}&date={end}", JsonOptions);
		pendingTasks.GetProperty("totalCount").GetInt32().ShouldBe(points[1].GetProperty("expectedRegisters").GetInt32());
		data.GetProperty("classes").EnumerateArray().Single().GetProperty("coverage").GetDouble().ShouldBe(50d);
		data.GetProperty("classes").EnumerateArray().Single().GetProperty("attendanceRate").ValueKind.ShouldBe(JsonValueKind.Null);
		foreach (var query in new[] { $"boardId={path.BoardId:D}", $"mediumId={path.MediumId:D}", $"standardId={path.StandardId:D}" })
		{
			var scoped = await admin.GetFromJsonAsync<JsonElement>(url + "&" + query, JsonOptions);
			scoped.GetProperty("points")[0].GetProperty("attendanceRate").GetDouble().ShouldBe(75d);
			scoped.GetProperty("points")[0].GetProperty("expectedRegisters").GetInt32().ShouldBe(2);
		}
		var filtered = await admin.GetFromJsonAsync<JsonElement>(url + $"&divisionId={firstDivision:D}", JsonOptions);
		filtered.GetProperty("points")[0].GetProperty("attendanceRate").GetDouble().ShouldBe(100d);
		(await admin.GetAsync(url + $"&divisionId={Guid.NewGuid():D}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var ordinary = AdminClient(ordinaryId, grants);
		(await ordinary.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var noReports = AdminClient(adminId, ShikshaMitraSubModulePermissions.Attendance,
			ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard);
		(await noReports.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}
}
