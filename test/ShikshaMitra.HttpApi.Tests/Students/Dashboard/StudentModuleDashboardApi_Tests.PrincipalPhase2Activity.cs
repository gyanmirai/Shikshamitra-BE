using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Principal_activity_and_enrollment_growth_respect_scope_permissions_and_verified_dates()
	{
		var principalId = await SeedUserAsync();
		var narrowPrincipalId = await SeedUserAsync();
		var administratorId = await SeedAdminAsync();
		DashboardAcademicPath path = null!;
		Guid divisionId = default;
		Guid outsideYear = default;
		var today = AdmissionReportCriteria.LocalDate(DateTime.UtcNow);
		var effective = today.AddDays(-5).ToDateTime(TimeOnly.MinValue);
		await WithTenantAsync(async services =>
		{
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
			path = await CreateDashboardAcademicPathAsync(services, DateTime.UtcNow);
			divisionId = (await CreateDashboardDivisionAsync(services, path.StandardId, "Growth A")).Id;
			var outside = await CreateDashboardAcademicPathAsync(services, DateTime.UtcNow);
			outsideYear = outside.YearId;
			var roles = services.GetRequiredService<IdentityRoleManager>();
			if (!await roles.RoleExistsAsync("Principal"))
				(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "Principal", tenant))).Succeeded.ShouldBeTrue();
			var users = services.GetRequiredService<IdentityUserManager>();
			(await users.AddToRoleAsync(await users.GetByIdAsync(principalId), "Principal")).Succeeded.ShouldBeTrue();
			(await users.AddToRoleAsync(await users.GetByIdAsync(narrowPrincipalId), "Principal")).Succeeded.ShouldBeTrue();
			var assignments = services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
			await assignments.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenant, userId: principalId, academicYearId: path.YearId), true);
			await assignments.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenant, userId: narrowPrincipalId,
				academicYearId: path.YearId, educationBoardId: path.BoardId, educationMediumId: path.MediumId,
				educationMediumStageId: path.StageId, standardId: path.StandardId, divisionId: divisionId), true);
			var setup = await SeedCaseAsync(services, principalId, divisionId, path);
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			var enrollment = await enrollments.GetAsync(setup.StudentEnrollmentId!.Value);
			enrollment.ConfirmAdmissionEffectiveDate(effective);
			enrollment.ConfirmAttendanceStart(effective);
			await enrollments.UpdateAsync(enrollment, true);
			var applications = services.GetRequiredService<IRepository<AdmissionApplication, Guid>>();
			var application = await applications.GetAsync(setup.ApplicationId);
			application.Submit();
			await applications.UpdateAsync(application, true);
			await services.GetRequiredService<IRepository<AdmissionInquiry, Guid>>().InsertAsync(new AdmissionInquiry(Guid.NewGuid(), tenant,
				Guid.NewGuid().ToString("N"), application.AdmissionCycleId, setup.OfferingId, "Growth fixture", "9898989898", null,
				AdmissionInquirySource.WalkIn, null) { CreationTime = DateTime.UtcNow }, true);
			await SeedCaseAsync(services, principalId, academicPath: outside);
		});

		var grants = new[] { ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard,
			P.AdmissionInquiries.View, P.AdmissionApplications.View, ShikshaMitraSubModulePermissions.Enrollment,
			P.StudentOnboarding.View, ShikshaMitraSubModulePermissions.StudentOnboarding,
			P.Records_StudentList.View, ShikshaMitraSubModulePermissions.Records };
		using var client = AdminClient(principalId, grants);
		var scope = $"academicYearId={path.YearId}&boardId={path.BoardId}&mediumId={path.MediumId}&standardId={path.StandardId}&divisionId={divisionId}";
		var todayRange = $"{scope}&from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}&groupBy=day";
		var activityResponse = await client.GetAsync($"{Root}/admin/activity?{todayRange}");
		activityResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await activityResponse.Content.ReadAsStringAsync());
		var activity = await activityResponse.Content.ReadFromJsonAsync<JsonElement>();
		var submitted = activity.GetProperty("milestones").EnumerateArray().Single(row => row.GetProperty("id").GetString() == "applicationsSubmitted");
		submitted.GetProperty("value").GetInt32().ShouldBe(1);
		var ownerList = await client.GetFromJsonAsync<JsonElement>($"/api/student/enrollment/admissions/applications?{scope}&dashboardActivity=applicationsSubmitted&activityFrom={today:yyyy-MM-dd}&activityTo={today:yyyy-MM-dd}");
		ownerList.GetProperty("data").GetProperty("totalCount").GetInt32().ShouldBe(1);
		(await client.GetAsync($"{Root}/admin/activity?academicYearId={outsideYear}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var growthUrl = $"{Root}/principal/enrollment-growth?{scope}&from={today.AddDays(-7):yyyy-MM-dd}&to={today:yyyy-MM-dd}&groupBy=day";
		var growthResponse = await client.GetAsync(growthUrl);
		growthResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await growthResponse.Content.ReadAsStringAsync());
		var growth = await growthResponse.Content.ReadFromJsonAsync<JsonElement>();
		growth.GetProperty("currentActiveStudents").GetInt32().ShouldBe(1);
		growth.GetProperty("unknownEnrollmentDates").GetInt32().ShouldBe(0);
		growth.GetProperty("netGrowth").GetInt32().ShouldBe(1);
		growth.GetProperty("points").EnumerateArray().Sum(point => point.GetProperty("newEnrollments").GetInt32()).ShouldBe(1);
		growth.GetProperty("points")[0].GetProperty("activeStudents").GetInt32().ShouldBe(0);
		growth.GetProperty("points")[7].GetProperty("activeStudents").GetInt32().ShouldBe(1);
		using var narrowPrincipal = AdminClient(narrowPrincipalId, grants);
		var narrowGrowth = await narrowPrincipal.GetFromJsonAsync<JsonElement>(growthUrl);
		narrowGrowth.GetProperty("currentActiveStudents").GetInt32().ShouldBe(1);
		narrowGrowth.GetProperty("points")[0].GetProperty("activeStudents").ValueKind.ShouldBe(JsonValueKind.Null);
		narrowGrowth.GetProperty("netGrowth").ValueKind.ShouldBe(JsonValueKind.Null);
		await WithTenantAsync(async services => { await SeedCaseAsync(services, principalId, divisionId, path); });
		var incomplete = await client.GetFromJsonAsync<JsonElement>(growthUrl);
		incomplete.GetProperty("currentActiveStudents").GetInt32().ShouldBe(2);
		incomplete.GetProperty("unknownEnrollmentDates").GetInt32().ShouldBe(1);
		incomplete.GetProperty("points")[0].GetProperty("activeStudents").ValueKind.ShouldBe(JsonValueKind.Null);
		incomplete.GetProperty("netGrowth").ValueKind.ShouldBe(JsonValueKind.Null);
		using var limited = AdminClient(principalId, grants.Where(value => value != P.Records_StudentList.View).ToArray());
		(await limited.GetAsync(growthUrl)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var administrator = AdminClient(administratorId, grants);
		(await administrator.GetAsync(growthUrl)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}
}
