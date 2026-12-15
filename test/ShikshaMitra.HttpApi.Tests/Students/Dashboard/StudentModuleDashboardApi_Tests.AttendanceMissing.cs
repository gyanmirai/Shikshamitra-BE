using System;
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
using ShikshaMitra.Students.Attendance.Settings;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Security.Claims;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Missing_register_list_matches_the_dashboard_count_and_filters_before_pagination()
	{
		var admin = await SeedAdminAsync();
		DashboardAcademicPath path = null!;
		await WithTenantAsync(async services => path = await CreateDashboardAcademicPathAsync(services, DateTime.UtcNow));
		using var client = AdminClient(admin, P.Attendance_MarkAttendance.View, ShikshaMitraSubModulePermissions.Attendance);
		var scope = $"academicYearId={path.YearId}&boardId={path.BoardId}&standardId={path.StandardId}";
		var sectionUrl = $"{Root}/sections/attendance?{scope}";
		var empty = await client.GetFromJsonAsync<StudentModuleDashboardSectionDto>(sectionUrl, JsonOptions);
		var schoolDate = empty!.AttendanceToday!.SchoolDate.Date;
		var priorDate = schoolDate.AddDays(-1);
		Guid missingDivisionId = default;
		await WithTenantAsync(async services =>
		{
			using var identity = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(
				new ClaimsIdentity([new Claim(AbpClaimTypes.UserId, admin.ToString()), new Claim(AbpClaimTypes.Role, "Admin")], "Test")));
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(path.YearId);
			var calendar = new AcademicCalendar(Guid.NewGuid(), tenant, path.MediumId, path.YearId, "Dashboard queue parity", year.StartDate, year.EndDate, isDefault: true);
			calendar.Publish(admin);
			await services.GetRequiredService<IRepository<AcademicCalendar, Guid>>().InsertAsync(calendar, true);
			await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertManyAsync([
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, priorDate, DayType.WorkingDay, "Regular day"),
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, schoolDate, DayType.WorkingDay, "Regular day")
			], true);
			var attendance = services.GetRequiredService<AttendanceManager>();
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			foreach (var status in new[] { "missing", "draft", "review" })
			{
				var division = await CreateDashboardDivisionAsync(services, path.StandardId, status);
				var item = await SeedCaseAsync(services, admin, division.Id, path);
				var enrollment = await enrollments.GetAsync(item.StudentEnrollmentId!.Value);
				enrollment.ConfirmAttendanceStart(priorDate);
				await enrollments.UpdateAsync(enrollment, true);
				if (status == "missing") missingDivisionId = division.Id;
				else
				{
					var header = await attendance.GetOrCreateAttendanceDayAsync(path.YearId, path.StandardId, division.Id, schoolDate);
					if (status == "review")
					{
						var policy = await services.GetRequiredService<AttendancePolicyResolver>().ResolveAsync(path.YearId, schoolDate);
						header.SaveRevision(Guid.NewGuid(), "submit", true, "earlier-roster", JsonSerializer.Serialize(policy.Options));
						await services.GetRequiredService<IAttendanceDayRepository>().UpdateAsync(header, true);
					}
				}
			}
		});
		var section = await client.GetFromJsonAsync<StudentModuleDashboardSectionDto>(sectionUrl, JsonOptions);
		var today = section!.AttendanceToday!;
		today.SchoolToday.ShouldBe(DateOnly.FromDateTime(schoolDate));
		today.Expected.ShouldBe(3);
		today.Missing.ShouldBe(1);
		today.Draft.ShouldBe(1);
		today.Submitted.ShouldBe(1);
		today.Review.ShouldBe(1);
		today.MissingHref.ShouldContain("status=missing");
		today.Href.ShouldNotContain("status=");
		today.Href.ShouldContain($"date={schoolDate:yyyy-MM-dd}");
		today.MissingHref.ShouldContain($"date={schoolDate:yyyy-MM-dd}");

		var queue = $"{Root}/attendance-registers?{scope}&maxResultCount=1";
		var pending = (await client.GetFromJsonAsync<PagedResultDto<StudentModuleDashboardRegisterDto>>(queue, JsonOptions))!;
		pending.TotalCount.ShouldBe(3);
		pending.Items.Single().Status.ShouldBe("review");
		var missing = (await client.GetFromJsonAsync<PagedResultDto<StudentModuleDashboardRegisterDto>>(queue + "&status=missing", JsonOptions))!;
		missing.TotalCount.ShouldBe(today.Missing!.Value);
		missing.Items.Single().DivisionId.ShouldBe(missingDivisionId);
		var nextPage = (await client.GetFromJsonAsync<PagedResultDto<StudentModuleDashboardRegisterDto>>(queue + "&status=missing&skipCount=1", JsonOptions))!;
		nextPage.TotalCount.ShouldBe(1);
		nextPage.Items.ShouldBeEmpty();
		(await client.GetAsync(queue + "&status=unknown")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var priorFilter = $"&date={priorDate:yyyy-MM-dd}";
		var prior = (await client.GetFromJsonAsync<StudentModuleDashboardSectionDto>(sectionUrl + priorFilter, JsonOptions))!.AttendanceToday!;
		prior.SchoolDate.Date.ShouldBe(priorDate);
		prior.SchoolToday.ShouldBe(today.SchoolToday);
		prior.Expected.ShouldBe(3);
		prior.Missing.ShouldBe(3);
		prior.Draft.ShouldBe(0);
		prior.Submitted.ShouldBe(0);
		prior.Href.ShouldContain($"date={priorDate:yyyy-MM-dd}");
		prior.MissingHref.ShouldContain($"date={priorDate:yyyy-MM-dd}");
		var priorMissing = (await client.GetFromJsonAsync<PagedResultDto<StudentModuleDashboardRegisterDto>>(
			queue + priorFilter + "&status=missing", JsonOptions))!;
		priorMissing.TotalCount.ShouldBe(prior.Missing!.Value);
		priorMissing.Items.Single().Date.Date.ShouldBe(priorDate);
		priorMissing.Items.Single().Href.ShouldContain($"date={priorDate:yyyy-MM-dd}");

		var outsideFilter = $"&date={schoolDate.AddDays(-45):yyyy-MM-dd}";
		var outside = (await client.GetFromJsonAsync<StudentModuleDashboardSectionDto>(sectionUrl + outsideFilter, JsonOptions))!.AttendanceToday!;
		outside.Availability.ShouldBe("outsideYear");
		outside.Expected.ShouldBeNull();
		(await client.GetFromJsonAsync<PagedResultDto<StudentModuleDashboardRegisterDto>>(queue + outsideFilter, JsonOptions))!
			.TotalCount.ShouldBe(0);

		var futureFilter = $"&date={schoolDate.AddDays(1):yyyy-MM-dd}";
		(await client.GetAsync(sectionUrl + futureFilter)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await client.GetAsync(queue + futureFilter)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await client.GetAsync(sectionUrl + "&date=invalid")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await client.GetAsync(queue + "&date=invalid")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	public async Task Birthday_view_enables_admin_records_without_student_list_access()
	{
		var admin = await SeedAdminAsync();
		using var client = AdminClient(admin, P.Records_Birthdays.View, ShikshaMitraSubModulePermissions.Records);
		var context = await ReadContextAsync(client);
		context.Links.Single().Id.ShouldBe("birthdays");
		context.Sections.ShouldBe(["records"]);
		var section = await client.GetFromJsonAsync<StudentModuleDashboardSectionDto>(
			$"{Root}/sections/records?academicYearId={Factory.SeededAcademicYearId}", JsonOptions);
		section!.Metrics.ShouldBeEmpty();
		(await client.GetAsync($"{Root}/class-strength?academicYearId={Factory.SeededAcademicYearId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		using var common = Permissions(P.Dashboard.View, P.Records_Birthdays.View, ShikshaMitraSubModulePermissions.Records);
		(await ReadContextAsync(common)).Links.ShouldBeEmpty();
	}
}
