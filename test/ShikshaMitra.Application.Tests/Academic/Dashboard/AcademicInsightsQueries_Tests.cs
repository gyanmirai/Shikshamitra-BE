using System;
using System.Linq;
using System.Threading.Tasks;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Security.Claims;
using Volo.Abp;
using Volo.Abp.Identity;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Validation;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.Constants.Permissions;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics;

namespace ShikshaMitra.Academic.Dashboard;

public class AcademicInsightsQueries_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	protected override void AfterAddApplication(IServiceCollection services)
	{
		base.AfterAddApplication(services);
		services.RemoveAll<IPermissionChecker>();
		services.AddTransient<IPermissionChecker, ShikshaMitraPermissionChecker>();
	}

	[Fact]
	public void Class_overview_contract_preserves_nullable_metrics_and_calendar_dates()
	{
		var dto = new AcademicClassOverviewDto(new(2026, 12, 29), new(2026, 12, 28), new(2027, 1, 3),
			[new() { StandardId = Guid.NewGuid(), StandardName = "Class 8", DivisionId = Guid.NewGuid(), DivisionName = "A" }]);
		using var document = JsonDocument.Parse(JsonSerializer.Serialize(dto, new JsonSerializerOptions(JsonSerializerDefaults.Web)
		{
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
		}));
		document.RootElement.GetProperty("asOfDate").GetString().ShouldBe("2026-12-29");
		document.RootElement.GetProperty("weekStart").GetString().ShouldBe("2026-12-28");
		document.RootElement.GetProperty("weekEnd").GetString().ShouldBe("2027-01-03");
		var row = document.RootElement.GetProperty("rows")[0];
		foreach (var metric in new[] { "teacherMapped", "enrolledStudents", "recordedProgress", "recordedProgressRecordCount",
			"savedTimetables", "weeklyEntries", "savedLessonPlans", "publishedTaskSchedules", "submissionsWithoutRecordedReview",
			"uncoveredPeriods", "missingLessonLogs", "overdueLessonPlans", "marksAwaitingReview" })
			row.GetProperty(metric).ValueKind.ShouldBe(JsonValueKind.Null);
	}

	[Fact]
	public Task Staff_Overview_Should_Return_All_Admin_Sections_In_Dashboard_Order() => WithUnitOfWorkAsync(async () =>
	{
		var tenant = Guid.NewGuid();
		using var selectedTenant = GetRequiredService<ICurrentTenant>().Change(tenant);
		var role = await GetRequiredService<IRepository<IdentityRole, Guid>>()
			.InsertAsync(new(Guid.NewGuid(), "admin", tenant), autoSave: true);
		var actor = new IdentityUser(Guid.NewGuid(), "insights-admin", "insights-admin@example.test", tenant);
		actor.AddRole(role.Id);
		await GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(actor, autoSave: true);
		using var principal = SignIn(tenant, actor.Id);
		var input = await CreateAcademicContextAsync();
		var result = await GetRequiredService<IAcademicInsightsAppService>().GetAsync(input);

		result.Sections.Select(x => x.Key).ToArray().ShouldBe([
			"classrooms", "student360", "calendar", "curriculum", "lesson", "timetable", "tasks",
			"evaluation", "exams", "reports", "notifications", "audits", "settings"]);
		result.Sections.ShouldAllBe(section => section.Status != "error");
	});

	[Fact]
	public async Task Staff_Overview_Uses_Persisted_Role_Grants_And_Observes_Explicit_Denials_On_The_Next_Read()
	{
		var tenant = Guid.NewGuid();
		var userId = Guid.NewGuid();
		using var selectedTenant = GetRequiredService<ICurrentTenant>().Change(tenant);
		var input = await WithUnitOfWorkAsync(async () =>
		{
			var role = await GetRequiredService<IRepository<IdentityRole, Guid>>()
				.InsertAsync(new(Guid.NewGuid(), "insights-coordinator", tenant), autoSave: true);
			var actor = new IdentityUser(userId, "insights-coordinator", "coordinator@example.test", tenant);
			actor.AddRole(role.Id);
			await GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(actor, autoSave: true);
			await GetRequiredService<IUserScopeAssignmentRepository>()
				.InsertAsync(new(Guid.NewGuid(), tenant, userId), autoSave: true);
			var permissions = GetRequiredService<IPermissionManager>();
			await permissions.SetAsync(P.Dashboard.View, "R", role.Name, true);
			await permissions.SetAsync(P.Notification.View, "R", role.Name, true);
			await permissions.SetAsync(P.CurriculumManagement_Reports.View, "R", role.Name, true);
			await permissions.SetAsync(P.CurriculumManagement_SettingsSubjectCreation.View, "R", role.Name, true);
			return await CreateAcademicContextAsync();
		});
		using var principal = SignIn(tenant, userId);
		var service = GetRequiredService<IAcademicInsightsAppService>();

		var allowed = await WithUnitOfWorkAsync(() => service.GetAsync(input));
		allowed.Sections.Select(section => section.Key).ToArray().ShouldBe(["student360", "reports", "notifications", "settings"]);
		allowed.Sections.Single(section => section.Key == "settings").Items.Single().Id.ShouldBe("subjects");
		await WithUnitOfWorkAsync(async () =>
		{
			var denies = GetRequiredService<IUserPermissionDenyStore>();
			await denies.SetDeniedAsync(userId, P.Notification.View, true);
			await denies.SetDeniedAsync(userId, P.CurriculumManagement_Reports.View, true);
		});

		var denied = await WithUnitOfWorkAsync(() => service.GetAsync(input));
		denied.Sections.Select(section => section.Key).ToArray().ShouldBe(["student360", "settings"]);
	}

	[Fact]
	public async Task Academic_attention_applies_source_grants_and_role_scope_independently()
	{
		var tenant = Guid.NewGuid();
		using var selectedTenant = GetRequiredService<ICurrentTenant>().Change(tenant);
		var userId = Guid.NewGuid();
		var input = await WithUnitOfWorkAsync(async () =>
		{
			var role = await GetRequiredService<IRepository<IdentityRole, Guid>>()
				.InsertAsync(new(Guid.NewGuid(), "attention-coordinator", tenant), autoSave: true);
			var actor = new IdentityUser(userId, "attention-coordinator", "coverage@example.test", tenant);
			actor.AddRole(role.Id);
			await GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(actor, autoSave: true);
			await GetRequiredService<IUserScopeAssignmentRepository>()
				.InsertAsync(new(Guid.NewGuid(), tenant, userId), autoSave: true);
			var permissionManager = GetRequiredService<IPermissionManager>();
			await permissionManager.SetAsync(P.Dashboard.View, "R", role.Name, true);
			return await CreateAcademicContextAsync();
		});
		using var principal = SignIn(tenant, userId);
		var service = GetRequiredService<IAcademicInsightsAppService>();
		var denied = await WithUnitOfWorkAsync(() => service.GetAttentionAsync(input));
		denied.Status.ShouldBe("unavailable");
		denied.Items.ShouldBeEmpty();
		denied.MarksReview.ShouldBeNull();
		denied.OverdueLessonPlans.ShouldBeNull();

		await WithUnitOfWorkAsync(() => GetRequiredService<IPermissionManager>()
			.SetAsync(P.CurriculumManagement_LessonPlan.View, "R", "attention-coordinator", true));
		var plansOnly = await WithUnitOfWorkAsync(() => service.GetAttentionAsync(input));
		plansOnly.Status.ShouldBe("ready");
		plansOnly.Items.ShouldBeEmpty();
		plansOnly.OverdueLessonPlans.ShouldNotBeNull().Count.ShouldBe(0);

		await WithUnitOfWorkAsync(() => GetRequiredService<IPermissionManager>()
			.SetAsync(P.Timetable_TimetableManagement.View, "R", "attention-coordinator", true));
		var allowed = await WithUnitOfWorkAsync(() => service.GetAttentionAsync(input));
		allowed.Items.Single().Key.ShouldBe("uncoveredPeriods");
		allowed.MarksReview.ShouldBeNull();

		await WithUnitOfWorkAsync(() => GetRequiredService<IPermissionManager>()
			.SetAsync(P.Examination_RecordMarks.View, "R", "attention-coordinator", true));
		var withMarks = await WithUnitOfWorkAsync(() => service.GetAttentionAsync(input));
		withMarks.MarksReview.ShouldNotBeNull().Count.ShouldBe(0);
	}

	[Fact]
	public async Task Class_overview_only_returns_permitted_divisions_and_source_granted_metrics()
	{
		var tenant = Guid.NewGuid();
		using var selectedTenant = GetRequiredService<ICurrentTenant>().Change(tenant);
		var userId = Guid.NewGuid();
		var fixture = await WithUnitOfWorkAsync(async () =>
		{
			var input = await CreateAcademicContextAsync();
			var stage = await GetRequiredService<IRepository<EducationMediumStage, Guid>>()
				.InsertAsync(new(Guid.NewGuid(), tenant, "Secondary", null, input.EducationMediumId), autoSave: true);
			var standard = await GetRequiredService<IRepository<Standard, Guid>>()
				.InsertAsync(new(Guid.NewGuid(), tenant, "Class 8", 8, stage.Id, null), autoSave: true);
			var divisions = GetRequiredService<IRepository<Division, Guid>>();
			var allowed = await divisions.InsertAsync(new(Guid.NewGuid(), tenant, "A", standard.Id, 30, ""), autoSave: true);
			var denied = await divisions.InsertAsync(new(Guid.NewGuid(), tenant, "B", standard.Id, 30, ""), autoSave: true);
			var role = await GetRequiredService<IRepository<IdentityRole, Guid>>()
				.InsertAsync(new(Guid.NewGuid(), "overview-coordinator", tenant), autoSave: true);
			var actor = new IdentityUser(userId, "overview-coordinator", "overview@example.test", tenant);
			actor.AddRole(role.Id);
			await GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(actor, autoSave: true);
			await GetRequiredService<IUserScopeAssignmentRepository>().InsertAsync(new(Guid.NewGuid(), tenant, userId,
				academicYearId: input.AcademicYearId, educationBoardId: input.BoardId, educationMediumId: input.EducationMediumId,
				educationMediumStageId: stage.Id, standardId: standard.Id, divisionId: allowed.Id), autoSave: true);
			var mappingPermission = ShikshaMitraSubmodulePermissions.ClassManagement.ClassTeacherAssignment.View;
			var permissions = GetRequiredService<IPermissionManager>();
			await permissions.SetAsync(P.Dashboard.View, "R", role.Name, true);
			await permissions.SetAsync(mappingPermission, "R", role.Name, true);
			var teachers = GetRequiredService<IRepository<ClassTeacher.ClassTeacher, Guid>>();
			await teachers.InsertAsync(new(Guid.NewGuid(), tenant, standard.Id, allowed.Id, Guid.NewGuid(), input.EducationMediumId), autoSave: true);
			await teachers.InsertAsync(new(Guid.NewGuid(), tenant, standard.Id, denied.Id, Guid.NewGuid(), input.EducationMediumId), autoSave: true);
			var subject = await GetRequiredService<IRepository<Subject, Guid>>()
				.InsertAsync(new(Guid.NewGuid(), tenant, "Mathematics", "#112233", input.EducationMediumId), autoSave: true);
			var assignment = await GetRequiredService<IRepository<AssignedSubject, Guid>>()
				.InsertAsync(new(Guid.NewGuid(), tenant, standard.Id, subject.Id, "MATH"), autoSave: true);
			var chapters = GetRequiredService<IRepository<AssignedSubjectChapter, Guid>>();
			var chapterOne = await chapters.InsertAsync(new(Guid.NewGuid(), assignment.Id, 1, "Numbers", DateTimeOffset.UtcNow,
				DateTimeOffset.UtcNow.AddDays(10)) { TenantId = tenant, AssignedSubjectId = assignment.Id }, autoSave: true);
			var chapterTwo = await chapters.InsertAsync(new(Guid.NewGuid(), assignment.Id, 2, "Fractions", DateTimeOffset.UtcNow,
				DateTimeOffset.UtcNow.AddDays(10)) { TenantId = tenant, AssignedSubjectId = assignment.Id }, autoSave: true);
			var progress = GetRequiredService<IRepository<ChapterProgress, Guid>>();
			await progress.InsertAsync(new(chapterOne.Id, allowed.Id) { Progress = 50 }, autoSave: true);
			await progress.InsertAsync(new(chapterTwo.Id, allowed.Id) { Progress = 100 }, autoSave: true);
			await progress.InsertAsync(new(chapterOne.Id, denied.Id) { Progress = 10 }, autoSave: true);
			return (Input: input, DivisionId: allowed.Id, StandardId: standard.Id, MappingPermission: mappingPermission);
		});

		using var principal = SignIn(tenant, userId);
		var service = GetRequiredService<IAcademicInsightsAppService>();
		var invalidOverview = new AcademicInsightsInput
		{
			AcademicYearId = fixture.Input.AcademicYearId, BoardId = fixture.Input.BoardId,
			EducationMediumId = fixture.Input.EducationMediumId, StandardId = fixture.StandardId
		};
		var invalid = await Should.ThrowAsync<AbpValidationException>(() => WithUnitOfWorkAsync(() =>
			service.GetClassOverviewAsync(invalidOverview)));
		invalid.ValidationErrors.Single().ErrorMessage.ShouldBe("Class overview requires the academic year, board and medium only.");
		var overview = await WithUnitOfWorkAsync(() => service.GetClassOverviewAsync(fixture.Input));
		var row = overview.Rows.Single();
		row.DivisionId.ShouldBe(fixture.DivisionId);
		row.DivisionName.ShouldBe("A");
		row.StandardId.ShouldBe(fixture.StandardId);
		row.StandardName.ShouldBe("Class 8");
		row.TeacherMapped.ShouldBe(true);
		row.RecordedProgress.ShouldBeNull();
		row.RecordedProgressRecordCount.ShouldBeNull();
		row.SavedTimetables.ShouldBeNull();
		row.WeeklyEntries.ShouldBeNull();
		row.SavedLessonPlans.ShouldBeNull();
		row.PublishedTaskSchedules.ShouldBeNull();
		row.SubmissionsWithoutRecordedReview.ShouldBeNull();
		row.UncoveredPeriods.ShouldBeNull();
		row.MissingLessonLogs.ShouldBeNull();
		row.OverdueLessonPlans.ShouldBeNull();
		row.MarksAwaitingReview.ShouldBeNull();

		await WithUnitOfWorkAsync(() => GetRequiredService<IPermissionManager>()
			.SetAsync(P.CurriculumManagement_ChapterManagement.View, "R", "overview-coordinator", true));
		var withProgress = await WithUnitOfWorkAsync(() => service.GetClassOverviewAsync(fixture.Input));
		withProgress.Rows.Single().RecordedProgress.ShouldBe(75);
		withProgress.Rows.Single().RecordedProgressRecordCount.ShouldBe(2);

		await WithUnitOfWorkAsync(() => GetRequiredService<IUserPermissionDenyStore>()
			.SetDeniedAsync(userId, fixture.MappingPermission, true));
		var afterDenial = await WithUnitOfWorkAsync(() => service.GetClassOverviewAsync(fixture.Input));
		afterDenial.Rows.Single().TeacherMapped.ShouldBeNull();
		await WithUnitOfWorkAsync(() => GetRequiredService<IUserPermissionDenyStore>()
			.SetDeniedAsync(userId, P.Dashboard.View, true));
		await Should.ThrowAsync<AbpAuthorizationException>(() => WithUnitOfWorkAsync(() =>
			service.GetClassOverviewAsync(fixture.Input)));
	}

	private IDisposable SignIn(Guid tenant, Guid actor) =>
		GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
			new Claim(AbpClaimTypes.UserId, actor.ToString()), new Claim(AbpClaimTypes.TenantId, tenant.ToString())], "test")));

	private async Task<AcademicInsightsInput> CreateAcademicContextAsync()
	{
		var year = await GetRequiredService<AcademicYearManager>().CreateAsync("Insights year", DateTime.Today.AddDays(-30), DateTime.Today.AddDays(300));
		await GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, autoSave: true);
		var board = await GetRequiredService<EducationBoardManager>().CreateAsync(year.Id, EducationBoardType.CBSE);
		await GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, autoSave: true);
		var medium = await GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "English");
		await GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, autoSave: true);
		return new() { AcademicYearId = year.Id, BoardId = board.Id, EducationMediumId = medium.Id };
	}

	[Fact]
	public Task Normal_Save_Shaped_Class_Teacher_Mappings_With_Null_Year_Must_Be_Visible() => WithUnitOfWorkAsync(async () =>
	{
		var tenant = Guid.NewGuid(); var year = Guid.NewGuid(); var medium = Guid.NewGuid(); var standard = Guid.NewGuid(); var stage = Guid.NewGuid();
		using var selectedTenant = GetRequiredService<ICurrentTenant>().Change(tenant);
		var repository = GetRequiredService<IRepository<ClassTeacher.ClassTeacher, Guid>>();
		var allowed = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
		var current = new ClassTeacher.ClassTeacher(Guid.NewGuid(), tenant, standard, allowed[0], Guid.NewGuid(), medium,
			educationMediumStageId: stage);
		current.AcademicYearId.ShouldBeNull();
		await repository.InsertAsync(current, autoSave: true);
		await repository.InsertAsync(new(Guid.NewGuid(), tenant, standard, allowed[1], Guid.NewGuid(), medium, academicYearId: year), autoSave: true);
		await repository.InsertAsync(new(Guid.NewGuid(), tenant, standard, allowed[2], Guid.NewGuid(), medium, academicYearId: Guid.NewGuid()), autoSave: true);
		await repository.InsertAsync(new(Guid.NewGuid(), tenant, standard, allowed[3], Guid.NewGuid(), medium, status: ClassTeacherAssignmentStatus.Draft), autoSave: true);
		await repository.InsertAsync(new(Guid.NewGuid(), tenant, standard, allowed[4], Guid.NewGuid(), Guid.NewGuid()), autoSave: true);
		await repository.InsertAsync(new(Guid.NewGuid(), tenant, standard, Guid.NewGuid(), Guid.NewGuid(), medium), autoSave: true);
		await repository.InsertAsync(new(Guid.NewGuid(), Guid.NewGuid(), standard, allowed[4], Guid.NewGuid(), medium), autoSave: true);
		var c = new AcademicInsightsContext(new() { AcademicYearId = year, BoardId = Guid.NewGuid(), EducationMediumId = medium }, tenant,
			new UserScopeContext { TenantId = tenant, DivisionIds = allowed.ToList() }, false, allowed.Select(id => new AcademicInsightDivision(id, standard, stage, id.ToString(), "Class")).ToList());
		var result = await GetRequiredService<AcademicInsightsTeachingReader>().ClassroomsAsync(c);
		result.Metrics.Single(x => x.Key == "mapped").Value.ShouldBe(2);
		result.Series.Single().Points.Single(x => x.Key == allowed[0].ToString()).Status.ShouldBe("mapped");
		result.Series.Single().Points.Where(x => x.Status == "mapped").Count().ShouldBe(2);
	});
	[Fact]
	public Task Context_Must_Reject_Inconsistent_Hierarchy_And_Missing_UserScope() => WithUnitOfWorkAsync(async () =>
	{
		var tenant = Guid.NewGuid(); using var selectedTenant = GetRequiredService<ICurrentTenant>().Change(tenant);
		var actor = new IdentityUser(Guid.NewGuid(), "insights-reader", "insights-reader@example.test", tenant);
		await GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(actor, autoSave: true);
		using var principal = GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
			new Claim(AbpClaimTypes.UserId, actor.Id.ToString()), new Claim(AbpClaimTypes.TenantId, tenant.ToString())], "test")));
		var year = await GetRequiredService<AcademicYearManager>().CreateAsync("Insights year", DateTime.Today.AddDays(-30), DateTime.Today.AddDays(300));
		await GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, autoSave: true);
		var board = await GetRequiredService<EducationBoardManager>().CreateAsync(year.Id, EducationBoardType.CBSE);
		await GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, autoSave: true);
		var medium = await GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "English");
		await GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, autoSave: true);
		var reader = GetRequiredService<AcademicInsightsContextReader>();
		var wrongYear = await Should.ThrowAsync<BusinessException>(() => reader.ReadAsync(new() { AcademicYearId = Guid.NewGuid(), BoardId = board.Id, EducationMediumId = medium.Id }));
		wrongYear.Code.ShouldBe("Academic:Insights:InvalidContext");
		var wrongMedium = await Should.ThrowAsync<BusinessException>(() => reader.ReadAsync(new() { AcademicYearId = year.Id, BoardId = board.Id, EducationMediumId = Guid.NewGuid() }));
		wrongMedium.Code.ShouldBe("Academic:Insights:InvalidContext");
		await Should.ThrowAsync<AbpAuthorizationException>(() => reader.ReadAsync(new() { AcademicYearId = year.Id, BoardId = board.Id, EducationMediumId = medium.Id }));
	});
	[Fact]
	public Task Direct_Application_Entry_Must_Reject_Anonymous_Host_And_Forged_Tenant_Identity() => WithUnitOfWorkAsync(async () =>
	{
		var tenant = GetRequiredService<ICurrentTenant>();
		var principal = GetRequiredService<ICurrentPrincipalAccessor>();
		var service = GetRequiredService<IAcademicInsightsAppService>();
		var input = new AcademicInsightsInput { AcademicYearId = Guid.NewGuid(), BoardId = Guid.NewGuid(), EducationMediumId = Guid.NewGuid() };
		using (tenant.Change(Guid.NewGuid()))
		using (principal.Change(new ClaimsPrincipal(new ClaimsIdentity())))
			await Should.ThrowAsync<AbpAuthorizationException>(() => service.GetAsync(input));
		using (tenant.Change(null))
		using (principal.Change(new ClaimsPrincipal(new ClaimsIdentity([new Claim(AbpClaimTypes.UserId, Guid.NewGuid().ToString())], "test"))))
			await Should.ThrowAsync<AbpAuthorizationException>(() => service.GetAsync(input));
		using (tenant.Change(Guid.NewGuid()))
		using (principal.Change(new ClaimsPrincipal(new ClaimsIdentity([new Claim(AbpClaimTypes.UserId, Guid.NewGuid().ToString()), new Claim(AbpClaimTypes.TenantId, Guid.NewGuid().ToString())], "test"))))
			await Should.ThrowAsync<AbpAuthorizationException>(() => service.GetAsync(input));
	});
	[Fact]
	public Task Lesson_Query_Must_Exclude_Other_Years_Divisions_And_Tenants() => WithUnitOfWorkAsync(async () =>
	{
		var tenant = Guid.NewGuid(); var year = Guid.NewGuid(); var division = Guid.NewGuid(); var standard = Guid.NewGuid();
		using var selectedTenant = GetRequiredService<ICurrentTenant>().Change(tenant);
		var repository = GetRequiredService<IRepository<LessonPlan, Guid>>();
		LessonPlan Plan(Guid school, Guid academicYear, Guid classroom) => new(Guid.NewGuid(), school, academicYear,
			Guid.NewGuid(), standard, classroom, Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, "Recorded lesson", 30);
		await repository.InsertAsync(Plan(tenant, year, division), autoSave: true);
		await repository.InsertAsync(Plan(tenant, Guid.NewGuid(), division), autoSave: true);
		await repository.InsertAsync(Plan(tenant, year, Guid.NewGuid()), autoSave: true);
		await repository.InsertAsync(Plan(Guid.NewGuid(), year, division), autoSave: true);
		var c = new AcademicInsightsContext(new() { AcademicYearId = year, BoardId = Guid.NewGuid(), EducationMediumId = Guid.NewGuid() }, tenant,
			new UserScopeContext { TenantId = tenant, DivisionIds = [division], IsAdmin = true }, false, [new(division, standard, Guid.NewGuid(), "Class A", "Class")]);
		var result = await GetRequiredService<AcademicInsightsTeachingReader>().LessonsAsync(c);
		result.Metrics.Single(x => x.Key == "plans").Value.ShouldBe(1);
		result.Series.Single().Points.Sum(x => x.Value).ShouldBe(1);
	});

	[Fact]
	public Task Empty_Queries_Must_Execute_Without_Manufacturing_Observations() => WithUnitOfWorkAsync(async () =>
	{
		var tenant = Guid.NewGuid(); using var selectedTenant = GetRequiredService<ICurrentTenant>().Change(tenant);
		var c = new AcademicInsightsContext(new() { AcademicYearId = Guid.NewGuid(), BoardId = Guid.NewGuid(), EducationMediumId = Guid.NewGuid() }, tenant,
			new UserScopeContext { TenantId = tenant }, false, []);
		var teaching = GetRequiredService<AcademicInsightsTeachingReader>();
		var tasks = GetRequiredService<AcademicInsightsTaskReader>();
		var sections = new[] { await teaching.CurriculumAsync(c), await teaching.TimetableAsync(c), await teaching.ExamsAsync(c),
			await tasks.TasksAsync(c), await tasks.EvaluationAsync(c), await GetRequiredService<AcademicInsightsStudentReader>().ReadAsync(c),
			await GetRequiredService<AcademicInsightsOperationalReader>().CalendarAsync(c) };
		sections.ShouldAllBe(x => x.Status == "empty");
		sections.SelectMany(x => x.Series).SelectMany(x => x.Points).ShouldBeEmpty();
	});
}
