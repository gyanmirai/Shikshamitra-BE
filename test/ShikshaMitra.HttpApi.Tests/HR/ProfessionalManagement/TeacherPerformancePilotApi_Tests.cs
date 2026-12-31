using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.Permissions;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Xunit;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.TeacherPerformancePilot;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class TeacherPerformancePilotApiFactory : ShikshaMitraApiTestFactory
{
	protected override bool InitializeTestData => false;

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureTestServices(services =>
		{
			services.RemoveAll<IPermissionChecker>();
			services.AddTransient<IPermissionChecker, ShikshaMitraPermissionChecker>();
		});
	}
}

[TestModule(TestTraits.Modules.HR)]
public partial class TeacherPerformancePilotApi_Tests(TeacherPerformancePilotApiFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<TeacherPerformancePilotApiFactory>
{
	private const string Root = "/api/hr/professional-management/pilot";

	[Theory]
	[InlineData("reviews")]
	[InlineData("review-cycles")]
	[InlineData("templates")]
	[InlineData("reports/sqaaf-audit-pack/export")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Retired_appraisal_routes_are_unavailable(string route)
	{
		var tenantId = await factory.CreateTenantAsync();
		using var client = As(tenantId, Guid.NewGuid());
		using var response = await client.GetAsync($"/api/hr/professional-management/{route}");
		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Pilot_context_requires_an_active_school_account_on_every_read()
	{
		var school = await factory.SeedAsync();
		using var teacher = As(school.Tenant, school.Teacher.User);
		using var first = await teacher.GetAsync($"{Root}/context");
		first.StatusCode.ShouldBe(HttpStatusCode.OK);
		await factory.InAsync(school.Tenant, async services =>
		{
			var users = services.GetRequiredService<Volo.Abp.Identity.IIdentityUserRepository>();
			var account = await users.GetAsync(school.Teacher.User);
			account.SetIsActive(false);
			await users.UpdateAsync(account, autoSave: true);
		});
		using var next = await teacher.GetAsync($"{Root}/context");
		next.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Pilot_context_is_unavailable_when_the_current_staff_link_is_ambiguous()
	{
		var school = await factory.SeedAsync();
		var config = Factory.Services.GetRequiredService<IConfiguration>();
		config[$"TeacherPerformancePilot:Tenants:{school.Tenant:D}:Mode"] = "Synthetic";
		config[$"TeacherPerformancePilot:Tenants:{school.Tenant:D}:Coaching"] = "true";
		using var teacher = As(school.Tenant, school.Teacher.User);
		using var mentor = As(school.Tenant, school.Mentor.User);
		using var before = await teacher.GetAsync($"{Root}/context");
		before.StatusCode.ShouldBe(HttpStatusCode.OK, await before.Content.ReadAsStringAsync());

		await factory.InAsync(school.Tenant, async services =>
		{
			var duplicate = await services.GetRequiredService<IEmployeeRepository>().GetAsync(school.Successor.Staff);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			db.Entry(duplicate).Property(x => x.UserId).CurrentValue = school.Teacher.User;
			await db.SaveChangesAsync();
		});

		using var ambiguous = await teacher.GetAsync($"{Root}/context");
		ambiguous.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await ambiguous.Content.ReadAsStringAsync());
		using var unaffected = await mentor.GetAsync($"{Root}/cohort/years");
		unaffected.StatusCode.ShouldBe(HttpStatusCode.OK, await unaffected.Content.ReadAsStringAsync());
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Staff_can_start_without_tenant_configuration_cohort_or_mentor_and_complete_a_personal_goal()
	{
		var school = await factory.SeedAsync();
		using var teacher = As(school.Tenant, school.Teacher.User);
		using var mentor = As(school.Tenant, school.Mentor.User);
		var context = (await teacher.GetFromJsonAsync<TeacherPilotContextDto>($"{Root}/context"))!;
		context.CanStart.ShouldBeTrue();
		context.CohortName.ShouldBeNull();
		context.Cpd.ShouldBeTrue();
		var command = new { requestId = Guid.NewGuid(), expectedRevision = 0 };
		using var denied = await mentor.PostAsJsonAsync($"{Root}/start", command);
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var started = await WriteAsync(teacher, HttpMethod.Post, "/start", command);
		(await WriteAsync(teacher, HttpMethod.Post, "/start", command)).Replayed.ShouldBeTrue();
		using var duplicate = await teacher.PostAsJsonAsync($"{Root}/start", command with { requestId = Guid.NewGuid() });
		duplicate.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		var path = $"/growth/{started.Id}/transition";
		var proposal = await WriteAsync(teacher, HttpMethod.Post, path, new
		{
			requestId = Guid.NewGuid(), expectedRevision = 0, operation = TeacherGrowthOperation.Propose,
			text = "Try collaborative work", action = "Pairs", date = school.Today
		});
		var own = (await teacher.GetFromJsonAsync<PagedResultDto<TeacherPilotGrowthDto>>($"{Root}/growth"))!.Items.Single();
		own.SelfDirected.ShouldBeTrue();
		own.ObservationShared.ShouldBeFalse();
		(await mentor.GetFromJsonAsync<PagedResultDto<TeacherPilotGrowthDto>>($"{Root}/growth"))!.Items.ShouldBeEmpty();
		var progress = await WriteAsync(teacher, HttpMethod.Post, path, new
		{
			requestId = Guid.NewGuid(), expectedRevision = proposal.AppliedRevision,
			operation = TeacherGrowthOperation.FollowUp, text = "Improved participation", date = school.Today
		});
		await WriteAsync(teacher, HttpMethod.Post, path, new
		{
			requestId = Guid.NewGuid(), expectedRevision = progress.AppliedRevision, operation = TeacherGrowthOperation.Complete
		});
		(await teacher.GetFromJsonAsync<PagedResultDto<TeacherPilotGrowthDto>>($"{Root}/growth"))!.Items.Single()
			.Status.ShouldBe(TeacherGoalStatus.Completed);
		await WriteAsync(teacher, HttpMethod.Post, "/cpd/claims", new
		{
			requestId = Guid.NewGuid(), expectedRevision = 0, activity = "Teaching materials", provider = "School",
			sessionReference = "Reference A", completedOn = school.Today,
			kind = TeacherCpdKind.PrescribedContribution, mode = TeacherCpdMode.Contribution
		});
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Named_coaching_and_verified_CPD_use_real_grants_and_current_membership()
	{
		var (tenant, year, teacher, mentor, successor, today) = await factory.SeedAsync();
		using var teacherClient = As(tenant, teacher.User);
		using var mentorClient = As(tenant, mentor.User);
		using var successorClient = As(tenant, successor.User);
		var config = Factory.Services.GetRequiredService<IConfiguration>();
		var modeKey = $"TeacherPerformancePilot:Tenants:{tenant:D}:Mode";
		config[modeKey] = "Disabled";
		using (var disabled = await mentorClient.GetAsync($"{Root}/context"))
			disabled.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		config[modeKey] = "Synthetic";
		config[$"TeacherPerformancePilot:Tenants:{tenant:D}:Coaching"] = "true";
		config[$"TeacherPerformancePilot:Tenants:{tenant:D}:Cpd"] = "true";

		var setup = await WriteAsync(mentorClient, HttpMethod.Put, "/cohort", new
		{
			requestId = Guid.NewGuid(), expectedRevision = 0, academicYearId = year, name = "Synthetic coaching",
			startsOn = today.AddDays(-5), endsOn = today.AddDays(5), cpdStartsOn = today.AddMonths(-2),
			cpdEndsOn = today.AddMonths(2), goalPrompt = "Try one change", gujaratiPrompt = "એક ફેરફાર અજમાવો",
			worksheetReference = "Signed school worksheet 2026", worksheetOfficerUserId = mentor.User
		});
		var enrollment = await WriteAsync(mentorClient, HttpMethod.Post, "/cohort/members", new
		{
			requestId = Guid.NewGuid(), expectedRevision = setup.AppliedRevision, teacherEmployeeId = teacher.Staff, mentorEmployeeId = mentor.Staff
		});
		var growthPath = $"/growth/{enrollment.Id}/transition";
		var proposal = new { requestId = Guid.NewGuid(), expectedRevision = 0, operation = TeacherGrowthOperation.Propose, text = "Use exit tickets", action = "Try one in Maths", date = today };
		var proposed = await WriteAsync(teacherClient, HttpMethod.Post, growthPath, proposal);
		(await WriteAsync(teacherClient, HttpMethod.Post, growthPath, proposal)).Replayed.ShouldBeTrue();
		using (var stale = await teacherClient.PostAsJsonAsync($"{Root}{growthPath}", proposal with { requestId = Guid.NewGuid() }))
			stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		var agrees = await WriteAsync(mentorClient, HttpMethod.Post, growthPath, new
		{
			requestId = Guid.NewGuid(), expectedRevision = proposed.AppliedRevision, operation = TeacherGrowthOperation.Agree, mentorRevision = 1
		});
		var observation = await WriteAsync(mentorClient, HttpMethod.Post, growthPath, new
		{
			requestId = Guid.NewGuid(), expectedRevision = agrees.AppliedRevision, operation = TeacherGrowthOperation.DraftObservation,
			mentorRevision = 1, text = "Private observation marker", support = "Checked understanding", action = "Review answers", date = today
		});
		(await GrowthAsync(teacherClient)).Items.Single().ObservationContext.ShouldBeNull();
		await WriteAsync(mentorClient, HttpMethod.Post, growthPath, new
		{
			requestId = Guid.NewGuid(), expectedRevision = observation.AppliedRevision, operation = TeacherGrowthOperation.ShareObservation, mentorRevision = 1
		});
		(await GrowthAsync(teacherClient)).Items.Single().ObservationContext.ShouldBe("Private observation marker");
		var members = (await mentorClient.GetFromJsonAsync<PagedResultDto<TeacherPilotMemberDto>>($"{Root}/cohort/members"))!;
		await WriteAsync(mentorClient, HttpMethod.Post, $"/cohort/members/{enrollment.Id}/reassign-mentor", new
		{
			requestId = Guid.NewGuid(), expectedRevision = members.Items.Single().Revision, mentorEmployeeId = successor.Staff, reason = "Staff rotation"
		});
		(await GrowthAsync(mentorClient)).Items.ShouldBeEmpty();
		var inherited = (await GrowthAsync(successorClient)).Items.Single();
		inherited.ObservationContext.ShouldBeNull();
		inherited.NeedsHandover.ShouldBeTrue();
		await WriteAsync(teacherClient, HttpMethod.Post, growthPath, new
		{
			requestId = Guid.NewGuid(), expectedRevision = inherited.Revision, operation = TeacherGrowthOperation.Handover,
			mentorRevision = inherited.MentorRevision, text = "Please check the next exit ticket"
		});
		(await GrowthAsync(successorClient)).Items.Single().Handover.ShouldBe("Please check the next exit ticket");

		var draft = await WriteAsync(teacherClient, HttpMethod.Post, "/cpd/claims", new
		{
			requestId = Guid.NewGuid(), expectedRevision = 0, activity = "Board evaluation duty", provider = "CBSE", completedOn = today,
			kind = TeacherCpdKind.PrescribedContribution, mode = TeacherCpdMode.Contribution
		});
		var submitted = await WriteAsync(teacherClient, HttpMethod.Post, $"/cpd/claims/{draft.Id}/submit", new
		{
			requestId = Guid.NewGuid(), expectedRevision = draft.AppliedRevision
		});
		var verified = await WriteAsync(mentorClient, HttpMethod.Post, $"/cpd/claims/{draft.Id}/decision", new
		{
			requestId = Guid.NewGuid(), expectedRevision = submitted.AppliedRevision, decision = TeacherCpdStatus.Verified,
			creditedMinutes = 360, channel = TeacherCpdChannel.SchoolComplex, domain = TeacherCpdDomain.ProfessionalGrowth,
			note = "Completion independently confirmed", evidenceReference = "Restricted reference"
		});
		var teacherClaim = (await teacherClient.GetFromJsonAsync<PagedResultDto<TeacherCpdClaimDto>>($"{Root}/cpd/claims"))!.Items.Single();
		teacherClaim.CreditedMinutes.ShouldBe(360);
		teacherClaim.VerifiedAttendanceMinutes.ShouldBeNull();
		teacherClaim.EvidenceReference.ShouldBeNull();
		(await mentorClient.GetFromJsonAsync<TeacherCpdWorksheetDto>($"{Root}/cpd/worksheet"))!.Totals.Single().Minutes.ShouldBe(360);
		var duplicate = await WriteAsync(teacherClient, HttpMethod.Post, "/cpd/claims", new
		{
			requestId = Guid.NewGuid(), expectedRevision = 0, activity = "Board evaluation duty", provider = "CBSE", completedOn = today,
			kind = TeacherCpdKind.PrescribedContribution, mode = TeacherCpdMode.Contribution
		});
		var duplicateSubmission = await WriteAsync(teacherClient, HttpMethod.Post, $"/cpd/claims/{duplicate.Id}/submit", new
		{
			requestId = Guid.NewGuid(), expectedRevision = duplicate.AppliedRevision
		});
		using (var duplicateCredit = await mentorClient.PostAsJsonAsync($"{Root}/cpd/claims/{duplicate.Id}/decision", new
		{
			requestId = Guid.NewGuid(), expectedRevision = duplicateSubmission.AppliedRevision, decision = TeacherCpdStatus.Verified,
			creditedMinutes = 360, channel = TeacherCpdChannel.SchoolComplex, domain = TeacherCpdDomain.ProfessionalGrowth,
			note = "Attempted duplicate credit for the same session"
		}))
			duplicateCredit.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await mentorClient.GetFromJsonAsync<TeacherCpdWorksheetDto>($"{Root}/cpd/worksheet"))!.Totals.Single().Minutes.ShouldBe(360);
		await WriteAsync(mentorClient, HttpMethod.Post, $"/cpd/claims/{draft.Id}/decision", new
		{
			requestId = Guid.NewGuid(), expectedRevision = verified.AppliedRevision, decision = TeacherCpdStatus.Reversed, note = "Correction needed"
		});
		(await mentorClient.GetFromJsonAsync<TeacherCpdWorksheetDto>($"{Root}/cpd/worksheet"))!.Totals.ShouldBeEmpty();

		await factory.InAsync(tenant, async services => await services.GetRequiredService<IRepository<UserPermissionDeny, Guid>>()
			.InsertAsync(new UserPermissionDeny(Guid.NewGuid(), tenant, teacher.User, Permissions.GrowthSelf), true));
		using (var denied = await teacherClient.GetAsync($"{Root}/growth"))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		config[modeKey] = "Paused";
		(await mentorClient.GetFromJsonAsync<TeacherPilotContextDto>($"{Root}/context"))!.Paused.ShouldBeTrue();
		using (var pause = await mentorClient.PutAsJsonAsync($"{Root}/cohort", new TeacherPilotCohortInput { Name = "Paused" }))
			pause.StatusCode.ShouldBe(HttpStatusCode.Conflict);
	}

	private async Task<PagedResultDto<TeacherPilotGrowthDto>> GrowthAsync(HttpClient client)
	{
		using var response = await client.GetAsync($"{Root}/growth");
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<PagedResultDto<TeacherPilotGrowthDto>>())!;
	}

	private static async Task<TeacherPilotCommandResult> WriteAsync(HttpClient client, HttpMethod method, string path, object body)
	{
		using var request = new HttpRequestMessage(method, $"{Root}{path}") { Content = JsonContent.Create(body) };
		using var response = await client.SendAsync(request);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<TeacherPilotCommandResult>())!;
	}

	private HttpClient As(Guid tenantId, Guid userId)
	{
		var client = CreateClientAs(userId);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenantId.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "pilot-staff");
		return client;
	}
}
