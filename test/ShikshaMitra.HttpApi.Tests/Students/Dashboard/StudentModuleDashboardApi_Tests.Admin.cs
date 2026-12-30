using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Records;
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
	public void Attention_blocker_uses_the_owning_blocked_first_rule_and_excludes_final_readiness()
	{
		var caseId = Guid.NewGuid();
		var steps = new[] {
			new StudentOnboardingStep(Guid.NewGuid(), null, caseId, StudentOnboardingStepKeys.FinalReadiness, "Final readiness", 0, true, StudentOnboardingStepStatus.Blocked),
			new StudentOnboardingStep(Guid.NewGuid(), null, caseId, "division", "Division assignment", 1, true),
			new StudentOnboardingStep(Guid.NewGuid(), null, caseId, "documents", "Required documents", 2, true, StudentOnboardingStepStatus.Blocked) };
		StudentOnboardingWorkSummary.PrimaryBlocker(steps, []).ShouldBe("Required documents");
		StudentOnboardingWorkSummary.PrimaryBlocker(steps.Take(2), []).ShouldBe("Division assignment");
	}

	[Fact]
	public async Task Record_approval_list_remains_scoped_without_dashboard_change_shortcuts()
	{
		var id = await SeedAdminAsync(); var expectedId = Guid.NewGuid();
		await WithTenantAsync(async services => {
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId); var other = Guid.Parse(TestAuthHandler.TestUserId);
			var studentId = (await SeedCaseAsync(services, id, Factory.SeededDivisionId)).StudentId;
			var repository = services.GetRequiredService<IRepository<StudentRecordChange, Guid>>();
			StudentRecordChange Item(Guid key, Guid requester, string stages, int required = 1) => new(key, tenant, studentId,
				Factory.SeededAcademicYearId, requester, "general", "Correction", key.ToString(), "Dashboard approval fixture", "{}", "{}", "{}", null, stages, required, DateTimeOffset.UtcNow.AddDays(1));
			await repository.InsertAsync(Item(expectedId, other, "[{\"roleNames\":[\"Admin\"]}]"), true);
			await repository.InsertAsync(Item(Guid.NewGuid(), id, "[{\"roleNames\":[\"Admin\"]}]"), true);
			await repository.InsertAsync(Item(Guid.NewGuid(), other, "[{\"roleNames\":[\"Principal\"]}]"), true);
			var prior = Item(Guid.NewGuid(), other, "[{\"roleNames\":[\"Admin\"]},{\"roleNames\":[\"Admin\"]}]", 2);
			prior.Approve(id); await repository.InsertAsync(prior, true);
			await services.GetRequiredService<IRepository<StudentRecordChangeDecision, Guid>>().InsertAsync(new(Guid.NewGuid(), tenant, prior.Id, id, 0, "Approved", "Prior decision"), true);
		});
		using var client = AdminClient(id, P.Records_Changes.View, P.Records_Changes.Approve, ShikshaMitraSubModulePermissions.Records);
		var context = await ReadContextAsync(client);
		context.Links.ShouldNotContain(link => link.Id == "changes");
		context.Sections.ShouldNotContain("records");
		var listResponse = await client.GetAsync($"/api/students/records/changes?academicYearId={Factory.SeededAcademicYearId}&approvableOnly=true");
		listResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await listResponse.Content.ReadAsStringAsync());
		var list = (await listResponse.Content.ReadFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<StudentRecordChangeDto>>(JsonOptions))!;
		list.TotalCount.ShouldBe(1); list.Items.Single().Id.ShouldBe(expectedId); list.Items.Single().CanApprove.ShouldBeTrue();

		using var withDirectory = AdminClient(id, P.Records_StudentList.View, P.Records_Changes.View,
			P.Records_Changes.Approve, ShikshaMitraSubModulePermissions.Records);
		var response = await withDirectory.GetAsync($"{Root}/sections/records?academicYearId={Factory.SeededAcademicYearId}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var section = (await response.Content.ReadFromJsonAsync<StudentModuleDashboardSectionDto>(JsonOptions))!;
		section.Metrics.ShouldContain(metric => metric.Id == "active");
		section.WorkGroups.ShouldNotContain(metric => metric.Id == "recordApprovals");
	}

	[Fact]
	public async Task Admin_attention_is_bounded_and_task_counts_use_the_selected_scope()
	{
		var id = await SeedAdminAsync();
		await WithTenantAsync(async services => {
			for (var index = 0; index < 6; index++) {
				var item = await SeedCaseAsync(services, id); item.RequireAttention("Required setup incomplete");
				await services.GetRequiredService<IRepository<ShikshaMitra.Students.StudentEnrollments.Onboarding.StudentOnboardingCase, Guid>>().UpdateAsync(item, true);
			}
		});
		using var client = AdminClient(id, P.StudentOnboarding.View, ShikshaMitraSubModulePermissions.StudentOnboarding);
		var url = $"{Root}/sections/admissions?academicYearId={Factory.SeededAcademicYearId}&boardId={Factory.SeededBoardId}";
		var response = await client.GetAsync(url);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var result = (await response.Content.ReadFromJsonAsync<StudentModuleDashboardSectionDto>(JsonOptions))!;
		result.AttentionTotalCount.ShouldBeGreaterThanOrEqualTo(6); result.AttentionItems.Count.ShouldBe(4);
		result.AttentionItems.ShouldAllBe(item => item.Href.Contains("?case=") && item.Href.Contains("dashboard=attention"));
		result.OnboardingTasks.Single(t => t.Id == "division").Value.ShouldBeGreaterThanOrEqualTo(6);
		result.OnboardingTasks.Single(t => t.Id == "ready").Value.ShouldBe(0);
		var today = await client.GetFromJsonAsync<StudentModuleDashboardSectionDto>(url + "&summaryOnly=true", JsonOptions);
		today!.Metrics.Select(metric => (metric.Id, metric.Value, metric.Href))
			.ShouldBe(result.Metrics.Select(metric => (metric.Id, metric.Value, metric.Href)));
		today.AttentionTotalCount.ShouldBe(result.AttentionTotalCount);
		today.AttentionItems.ShouldBeEmpty();
		today.OnboardingTasks.ShouldBeEmpty();
		var filtered = await client.GetFromJsonAsync<StudentModuleDashboardSectionDto>($"{Root}/sections/admissions?academicYearId={Factory.SeededAcademicYearId}&boardId={Guid.NewGuid()}", JsonOptions);
		filtered!.Metrics.ShouldAllBe(metric => metric.Value == 0); filtered.AttentionItems.ShouldBeEmpty();
	}

	[Fact]
	public async Task Dashboard_filters_do_not_require_student_directory_permission_and_reject_foreign_years()
	{
		var id = await SeedAdminAsync(); using var client = AdminClient(id, P.StudentOnboarding.View, ShikshaMitraSubModulePermissions.StudentOnboarding);
		var response = await client.GetAsync($"{Root}/filters?academicYearId={Factory.SeededAcademicYearId}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var filters = await response.Content.ReadFromJsonAsync<StudentModuleDashboardFiltersDto>(JsonOptions);
		filters!.Boards.ShouldContain(b => b.Id == Factory.SeededBoardId);
		filters.Divisions.ShouldContain(d => d.Id == Factory.SeededDivisionId && d.ParentId == Factory.SeededStandardId);
		(await client.GetAsync($"{Root}/filters?academicYearId={Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var denied = Permissions();
		(await denied.GetAsync($"{Root}/filters?academicYearId={Factory.SeededAcademicYearId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task Dashboard_filters_and_task_selection_read_one_hierarchy_and_exclude_sibling_divisions_on_reload()
	{
		var actor = await SeedUserAsync();
		DashboardAcademicPath path = null!;
		Guid allowed = default, sibling = default;
		await WithTenantAsync(async services =>
		{
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
			path = await CreateDashboardAcademicPathAsync(services, DateTime.UtcNow);
			allowed = (await CreateDashboardDivisionAsync(services, path.StandardId, "Visible")).Id;
			sibling = (await CreateDashboardDivisionAsync(services, path.StandardId, "Excluded")).Id;
			var roles = services.GetRequiredService<IdentityRoleManager>();
			if (!await roles.RoleExistsAsync("Principal"))
				(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "Principal", tenant))).Succeeded.ShouldBeTrue();
			var users = services.GetRequiredService<IdentityUserManager>();
			(await users.AddToRoleAsync(await users.GetByIdAsync(actor), "Principal")).Succeeded.ShouldBeTrue();
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new UserScopeAssignment(
				Guid.NewGuid(), tenant, userId: actor, academicYearId: path.YearId, educationBoardId: path.BoardId,
				educationMediumId: path.MediumId, educationMediumStageId: path.StageId, standardId: path.StandardId, divisionId: allowed), true);
		});
		using var client = AdminClient(actor, ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard,
			ShikshaMitraSubModulePermissions.StudentOnboarding, P.StudentOnboarding.View);
		var counter = ((StudentModuleDashboardApiTestFactory)Factory).Counter;
		var tasks = $"{Root}/admin/tasks?academicYearId={path.YearId}&standardId={path.StandardId}";
		for (var visit = 0; visit < 2; visit++)
		{
			counter.Begin();
			var filters = await client.GetFromJsonAsync<StudentModuleDashboardFiltersDto>($"{Root}/filters?academicYearId={path.YearId}", JsonOptions);
			var commands = counter.End();
			filters!.Boards.Single().Id.ShouldBe(path.BoardId);
			filters.Mediums.Single().ParentId.ShouldBe(path.BoardId);
			filters.Standards.Single().StageId.ShouldBe(path.StageId);
			filters.Divisions.Single().Id.ShouldBe(allowed);
			filters.Divisions.Single().ParentId.ShouldBe(path.StandardId);
			commands.Count(sql => sql.Contains("academic_Standards", StringComparison.OrdinalIgnoreCase) &&
				sql.Contains("academic_EducationMediumStages", StringComparison.OrdinalIgnoreCase) &&
				sql.Contains("academic_EducationBoards", StringComparison.OrdinalIgnoreCase)).ShouldBe(1);
			var result = await client.GetFromJsonAsync<StudentAdminDashboardTasksDto>($"{tasks}&divisionId={allowed}", JsonOptions);
			result!.Queues.Select(queue => queue.Id).ShouldBe(["setup-overdue", "onboarding-ready"]);
			result.Queues.ShouldAllBe(queue => queue.Count == 0);
			(await client.GetAsync($"{tasks}&divisionId={sibling}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}
	}

	[Fact]
	public async Task Attendance_pending_queue_requires_owning_permission_and_supports_filtered_empty_population()
	{
		var id = await SeedAdminAsync(); using var denied = AdminClient(id);
		var url = $"{Root}/attendance-registers?academicYearId={Factory.SeededAcademicYearId}";
		(await denied.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var client = AdminClient(id, P.Attendance_MarkAttendance.View, ShikshaMitraSubModulePermissions.Attendance);
		var response = await client.GetAsync(url + $"&boardId={Guid.NewGuid()}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var queue = await response.Content.ReadFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<StudentModuleDashboardRegisterDto>>(JsonOptions);
		queue!.TotalCount.ShouldBe(0); queue.Items.ShouldBeEmpty();
		(await client.GetAsync(url + "&maxResultCount=101")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	private HttpClient AdminClient(Guid id, params string[] permissions)
	{
		var client = Permissions(permissions.Prepend(P.Dashboard.View).ToArray());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, id.ToString()); return client;
	}

	private async Task<Guid> SeedAdminAsync()
	{
		var id = await SeedUserAsync();
		await WithTenantAsync(async services => {
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId); var roles = services.GetRequiredService<IdentityRoleManager>();
			if (!await roles.RoleExistsAsync("Admin")) (await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "Admin", tenant))).Succeeded.ShouldBeTrue();
			var users = services.GetRequiredService<IdentityUserManager>();
			(await users.AddToRoleAsync(await users.GetByIdAsync(id), "Admin")).Succeeded.ShouldBeTrue();
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenant, userId: id), true);
		});
		return id;
	}
}
