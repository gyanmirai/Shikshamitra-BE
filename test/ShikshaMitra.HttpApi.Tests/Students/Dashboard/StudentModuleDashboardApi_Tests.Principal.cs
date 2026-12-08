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
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public void Principal_dashboard_mode_respects_admin_precedence_and_other_staff_modes()
	{
		StudentModuleDashboardCatalog.ResolveMode(["Principal", "teacher"]).ShouldBe("principal");
		StudentModuleDashboardCatalog.ResolveMode(["Principal", "Admin"]).ShouldBe("admin");
		StudentModuleDashboardCatalog.ResolveMode(["VicePrincipal"]).ShouldBe("leadership");
		StudentModuleDashboardCatalog.ResolveMode(["head-of-department"]).ShouldBe("hod");
		StudentModuleDashboardCatalog.ResolveMode(["HOD", "Class Teacher"]).ShouldBe("hod");
		StudentModuleDashboardCatalog.ResolveMode(["HOD", "Principal"]).ShouldBe("principal");
		StudentModuleDashboardCatalog.ResolveMode(["Class Teacher"]).ShouldBe("teacher");
	}

	[Fact]
	public async Task Principal_dashboard_matches_scoped_owning_lists_and_gates_decisions()
	{
		var userId = await SeedUserAsync();
		DashboardAcademicPath path = null!;
		Guid unrelatedYear = default;
		Guid activeDivision = default;
		await WithTenantAsync(async services =>
		{
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			path = await CreateDashboardAcademicPathAsync(services);
			activeDivision = (await CreateDashboardDivisionAsync(services, path.StandardId, "A")).Id;
			var outside = await CreateDashboardAcademicPathAsync(services);
			unrelatedYear = outside.YearId;
			var roles = services.GetRequiredService<IdentityRoleManager>();
			if (!await roles.RoleExistsAsync("Principal"))
				(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "Principal", tenantId))).Succeeded.ShouldBeTrue();
			var users = services.GetRequiredService<IdentityUserManager>();
			(await users.AddToRoleAsync(await users.GetByIdAsync(userId), "Principal")).Succeeded.ShouldBeTrue();
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new UserScopeAssignment(Guid.NewGuid(),
				tenantId, userId: userId, academicYearId: path.YearId, educationBoardId: path.BoardId, educationMediumId: path.MediumId,
				educationMediumStageId: path.StageId, standardId: path.StandardId), true);
			var overdue = await SeedCaseAsync(services, userId, academicPath: path, dueAt: DateTime.UtcNow.AddDays(-2));
			var future = await SeedCaseAsync(services, userId, academicPath: path);
			future.RequireAttention("Still needs review");
			var cases = services.GetRequiredService<IRepository<StudentOnboardingCase, Guid>>();
			await cases.UpdateAsync(future, true);
			var ready = await SeedCaseAsync(services, userId, academicPath: path);
			ready.RecordPlacement(activeDivision, Guid.NewGuid(), DateTime.UtcNow);
			ready.RecordIdentifier(null, 2, DateTime.UtcNow);
			ready.MarkReady(DateTime.UtcNow);
			var snapshots = services.GetRequiredService<OnboardingRequirementSnapshotService>();
			await snapshots.CaptureAsync(overdue);
			await snapshots.CaptureAsync(ready);
			await cases.UpdateAsync(overdue, true);
			await cases.UpdateAsync(ready, true);
			await SeedCaseAsync(services, userId, activeDivision, path);
			await SeedCaseAsync(services, userId, academicPath: outside, dueAt: DateTime.UtcNow.AddDays(-2));
			var applications = services.GetRequiredService<IRepository<AdmissionApplication, Guid>>();
			var application = await applications.GetAsync(overdue.ApplicationId);
			var instance = await services.GetRequiredService<IRepository<AdmissionApplicationWorkflowInstance, Guid>>().InsertAsync(
				new AdmissionApplicationWorkflowInstance(Guid.NewGuid(), tenantId, application.Id, application.WorkflowDefinitionId), true);
			var definition = await services.GetRequiredService<IRepository<AdmissionWorkflowStageDefinition, Guid>>().InsertAsync(
				new AdmissionWorkflowStageDefinition(Guid.NewGuid(), application.WorkflowDefinitionId, "APPROVAL", "Approval", AdmissionWorkflowStageType.Approval, 1, true, false, null, null), true);
			var stage = new AdmissionApplicationStageInstance(Guid.NewGuid(), tenantId, instance.Id, definition.Id, definition.Code,
				definition.Name, definition.StageType, definition.DisplayOrder, true);
			await services.GetRequiredService<IRepository<AdmissionApplicationStageInstance, Guid>>().InsertAsync(stage, true);
			application.SetCurrentStage(stage.Id);
			application.Submit();
			await applications.UpdateAsync(application, true);
			var inquiries = services.GetRequiredService<IRepository<AdmissionInquiry, Guid>>();
			var pipelineInquiry = await inquiries.InsertAsync(new AdmissionInquiry(Guid.NewGuid(), tenantId, Guid.NewGuid().ToString("N"),
				application.AdmissionCycleId, overdue.OfferingId, "Pipeline fixture", "9898989898", null, AdmissionInquirySource.WalkIn, null), true);
			var applicants = services.GetRequiredService<IRepository<AdmissionApplicant, Guid>>();
			var familyId = (await applicants.GetAsync(overdue.ApplicantId)).FamilyId;
			var pipelineApplicant = await applicants.InsertAsync(new AdmissionApplicant(Guid.NewGuid(), tenantId, familyId,
				"Pipeline", null, "Fixture", null, null, null, Guid.NewGuid()), true);
			await applications.InsertAsync(new AdmissionApplication(Guid.NewGuid(), tenantId, Guid.NewGuid().ToString("N"),
				pipelineApplicant.Id, pipelineInquiry.Id, application.AdmissionCycleId, overdue.OfferingId, application.WorkflowDefinitionId,
				application.FormDefinitionId), true);
		});

		var grants = new[] { P.StudentOnboarding.View, ShikshaMitraSubModulePermissions.StudentOnboarding,
			P.Records_StudentList.View, ShikshaMitraSubModulePermissions.Records, P.AdmissionApplications.View,
			ShikshaMitraSubModulePermissions.Enrollment };
		using var authorized = AdminClient(userId, [.. grants, P.AdmissionApplications.Decide]);
		using var readOnly = AdminClient(userId, grants);
		var context = await ReadContextAsync(authorized);
		context.Mode.ShouldBe("principal");
		var scope = $"academicYearId={path.YearId}&boardId={path.BoardId}&mediumId={path.MediumId}&standardId={path.StandardId}";
		var filter = await authorized.GetFromJsonAsync<StudentModuleDashboardFiltersDto>($"{Root}/filters?academicYearId={path.YearId}", JsonOptions);
		filter!.Boards.Select(item => item.Id).ShouldBe([path.BoardId]);
		(await authorized.GetAsync($"{Root}/filters?academicYearId={unrelatedYear}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var admissions = await authorized.GetFromJsonAsync<StudentModuleDashboardSectionDto>($"{Root}/sections/admissions?{scope}", JsonOptions);
		var pending = admissions!.WorkGroups.Single(item => item.Id == "admissionDecisions");
		var applicationList = await authorized.GetFromJsonAsync<JsonElement>($"/api/student/enrollment/admissions/applications?{scope}&pendingDecisionOnly=true&decisionWorkspaceOnly=true&maxResultCount=1");
		pending.Value.ShouldBe(1);
		pending.Value.ShouldBe(applicationList.GetProperty("data").GetProperty("totalCount").GetInt32());
		var restrictedAdmissions = await readOnly.GetFromJsonAsync<StudentModuleDashboardSectionDto>($"{Root}/sections/admissions?{scope}", JsonOptions);
		restrictedAdmissions!.WorkGroups.ShouldNotContain(item => item.Id == "admissionDecisions");
		var pipeline = await authorized.GetFromJsonAsync<JsonElement>($"/api/student/enrollment/admissions/applications/pipeline?{scope}&maxResultCount=1");
		pipeline.GetProperty("data").GetProperty("totalCount").GetInt32().ShouldBe(1);
		admissions.Metrics.Single(item => item.Id == "pipeline").Value.ShouldBe(1);

		var overdueWork = admissions.WorkGroups.Single(item => item.Id == "overdueSetup");
		overdueWork.Href.ShouldContain("dashboard=overdue");
		using var overdueResponse = await authorized.GetAsync($"/api/student/onboarding?{scope}&dashboardQueue=overdue&maxResultCount=1");
		overdueResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await overdueResponse.Content.ReadAsStringAsync());
		var onboardingList = await overdueResponse.Content.ReadFromJsonAsync<JsonElement>();
		overdueWork.Value.ShouldBe(1);
		overdueWork.Value.ShouldBe(onboardingList.GetProperty("data").GetProperty("totalCount").GetInt32());
		admissions.Metrics.Single(metric => metric.Id == "setup").Value.ShouldBe(3);
		using var readyResponse = await authorized.GetAsync($"/api/student/onboarding?{scope}&dashboardQueue=ready&maxResultCount=1");
		readyResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await readyResponse.Content.ReadAsStringAsync());
		var readyList = await readyResponse.Content.ReadFromJsonAsync<JsonElement>();
		readyList.GetProperty("data").GetProperty("totalCount").GetInt32().ShouldBe(1);
		admissions.Metrics.Single(metric => metric.Id == "ready").Value.ShouldBe(1);

		using var attendance = AdminClient(userId, P.Attendance_MarkAttendance.View, ShikshaMitraSubModulePermissions.Attendance);
		(await attendance.GetAsync($"{Root}/attendance-registers?{scope}&status=all")).StatusCode.ShouldBe(HttpStatusCode.OK);

		var divisionScope = $"{scope}&divisionId={activeDivision}";
		var records = await authorized.GetFromJsonAsync<StudentModuleDashboardSectionDto>($"{Root}/sections/records?{divisionScope}", JsonOptions);
		var active = records!.Metrics.Single(item => item.Id == "classStrengthActive");
		var directory = await authorized.GetFromJsonAsync<JsonElement>($"/api/students/records/directory?{divisionScope}&population=Active&activeEnrollmentOnly=true");
		var classStrength = await authorized.GetFromJsonAsync<JsonElement>($"{Root}/class-strength?{divisionScope}");
		active.Href.ShouldContain("dashboard=class-strength");
		active.Value.ShouldBe(1);
		active.Value.ShouldBe(directory.GetProperty("data").GetProperty("totalCount").GetInt32());
		active.Value.ShouldBe(classStrength.GetProperty("items")[0].GetProperty("totalStudents").GetInt32());
	}
}
