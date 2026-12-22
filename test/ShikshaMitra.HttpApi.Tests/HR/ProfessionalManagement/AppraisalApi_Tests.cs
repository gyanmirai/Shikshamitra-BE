using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.PermissionManagement;
using Xunit;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Appraisal;
using School = ShikshaMitra.HR.ProfessionalManagement.TeacherPerformancePilotApiFactory.PilotSchool;

namespace ShikshaMitra.HR.ProfessionalManagement;

[TestModule(TestTraits.Modules.HR)]
public partial class AppraisalApi_Tests(TeacherPerformancePilotApiFactory factory, Xunit.Abstractions.ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory), IClassFixture<TeacherPerformancePilotApiFactory>
{
	private const string Root = "/api/hr/professional-management/appraisals";

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Ratings_stay_private_until_publication_and_disputes_require_an_independent_decision()
	{
		var (school, resolverId) = await SetupAsync();
		using var manager = AppraisalClient(school, school.Successor.User);
		using var staff = AppraisalClient(school, school.Teacher.User);
		using var reviewer = AppraisalClient(school, school.Mentor.User);
		using var resolver = AppraisalClient(school, resolverId);
		await PostAsync(manager, "/cycles", Cycle(school));
		await PostAsync(manager, "/cycles", Cycle(school), HttpStatusCode.Conflict);
		var item = (await ListAsync(staff, school)).Items.Single();
		item.CanReflect.ShouldBeTrue();
		(await ListAsync(resolver, school)).TotalCount.ShouldBe(0);
		var path = $"/reviews/{item.Id}";
		var reflection = new { expectedRevision = 1, reflection = "Used bilingual exit tickets" };
		await PostAsync(staff, path + "/reflect", reflection);
		await PostAsync(staff, path + "/reflect", reflection, HttpStatusCode.Conflict);
		await PostAsync(reviewer, path + "/review", new
		{
			expectedRevision = 2,
			ratings = new[] { new AppraisalRating(4, "Work samples"), new AppraisalRating(3, "Lesson log") },
			feedback = "Private draft",
			developmentPlan = "Peer observation"
		});
		var draft = await staff.GetFromJsonAsync<AppraisalDetailDto>(Root + path);
		draft!.Ratings.ShouldBeNull();
		draft.Feedback.ShouldBeNull();
		var reportPath = $"{Root}/insights?academicYearId={school.Year}";
		var report = (await manager.GetFromJsonAsync<AppraisalYearReportDto[]>(reportPath))!.First();
		report.Summary.Total.ShouldBe(1);
		report.Summary.Average.ShouldBeNull();
		report.Competencies.ShouldBeEmpty();
		report.VerifiedCpdMinutes.ShouldBeNull();
		(await staff.GetAsync(reportPath)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		draft.WeightedScore.ShouldBeNull();
		draft.DevelopmentPlan.ShouldBeNull();
		await PostAsync(reviewer, path + "/publish", new { expectedRevision = 3 }, HttpStatusCode.Forbidden);
		await PostAsync(manager, path + "/publish", new { expectedRevision = 3 });
		var published = await staff.GetFromJsonAsync<AppraisalDetailDto>(Root + path);
		published!.WeightedScore.ShouldBe(3.6m);
		published.CanRespond.ShouldBeTrue();
		await PostAsync(staff, path + "/respond", new { expectedRevision = 4, dispute = true, response = "Please include the second term." });
		var decision = new
		{
			expectedRevision = 5, resolution = "Reviewed second term work",
			ratings = new[] { new AppraisalRating(4, "Work samples"), new AppraisalRating(5, "Second term log") }
		};
		await PostAsync(manager, path + "/resolve", decision, HttpStatusCode.Forbidden);
		await PostAsync(resolver, path + "/resolve", decision);
		var final = await staff.GetFromJsonAsync<AppraisalDetailDto>(Root + path);
		final!.Status.ShouldBe("Resolved");
		final.WeightedScore.ShouldBe(4.4m);
		final.OriginalRatings![1].Score.ShouldBe(3);
		final.History.Length.ShouldBe(6);
		report = (await manager.GetFromJsonAsync<AppraisalYearReportDto[]>(reportPath))!.First();
		report.Summary.Average.ShouldBe(4.4m);
		report.Summary.Completed.ShouldBe(1);
		report.Competencies.Single(x => x.Name == "Assessment").Average.ShouldBe(5m);
		report.Departments.Single().Completed.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Grants_are_distinct_from_coaching_and_rechecked_after_revocation_and_across_schools()
	{
		var pilot = await factory.SeedAsync();
		using var coach = AppraisalClient(pilot, pilot.Mentor.User);
		using var denied = await coach.GetAsync(Root + "/years");
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var (school, _) = await SetupAsync();
		using var manager = AppraisalClient(school, school.Successor.User);
		using var staff = AppraisalClient(school, school.Teacher.User);
		await PostAsync(staff, "/cycles", Cycle(school), HttpStatusCode.Forbidden);
		var invalid = Cycle(school);
		invalid.Assignments = [new(school.Teacher.Staff, school.Successor.Staff)];
		await PostAsync(manager, "/cycles", invalid, HttpStatusCode.BadRequest);
		invalid.Assignments = [new(school.Teacher.Staff, pilot.Mentor.Staff)];
		await PostAsync(manager, "/cycles", invalid, HttpStatusCode.Forbidden);
		await PostAsync(manager, "/cycles", Cycle(school));
		var review = (await ListAsync(staff, school)).Items.Single();
		var (other, _) = await SetupAsync();
		using var stranger = AppraisalClient(other, other.Successor.User);
		using var foreign = await stranger.GetAsync($"{Root}/reviews/{review.Id}");
		await foreign.ShouldDenyWithoutDataAsync("reviewerId");
		await factory.InAsync(school.Tenant, async services => await services.GetRequiredService<IRepository<UserPermissionDeny, Guid>>()
			.InsertAsync(new UserPermissionDeny(Guid.NewGuid(), school.Tenant, school.Teacher.User, Permissions.Self), true));
		using var revoked = await staff.GetAsync($"{Root}/reviews/{review.Id}");
		revoked.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		await revoked.ShouldDenyWithoutDataAsync("reviewerId");
		var afterDenial = Cycle(school);
		afterDenial.Name = "Second term";
		await PostAsync(manager, "/cycles", afterDenial, HttpStatusCode.BadRequest);
		(await ListAsync(manager, school)).TotalCount.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Review_columns_apply_to_visible_records_before_paging()
	{
		var (school, resolverId) = await SetupAsync();
		using var manager = AppraisalClient(school, school.Successor.User);
		using var resolver = AppraisalClient(school, resolverId);
		var cycle = Cycle(school);
		await PostAsync(manager, "/cycles", cycle);
		cycle.Name = "Annual review";
		cycle.EndsOn = cycle.EndsOn.AddDays(1);
		await PostAsync(manager, "/cycles", cycle);
		var url = $"{Root}/reviews?academicYearId={school.Year}&maxResultCount=1";
		async Task<PagedResultDto<AppraisalSummaryDto>> Read(string criteria) =>
			(await manager.GetFromJsonAsync<PagedResultDto<AppraisalSummaryDto>>(url + criteria))!;

		var first = await Read("&sortBy=cycleName");
		first.TotalCount.ShouldBe(2);
		var row = first.Items.Single();
		row.CycleName.ShouldBe(cycle.Name);
		(await Read("&sortBy=cycleName&descending=true")).Items.Single().CycleName.ShouldBe("Term review");
		(await Read("&sortBy=endsOn&skipCount=1")).Items.Single().Id.ShouldBe(row.Id);
		static string Filter(string column, string type, string value) =>
			$"&filters[0].column={column}&filters[0].type={type}&filters[0].value={Uri.EscapeDataString(value)}";
		foreach (var (column, type, value) in new[]
		{
			("employeeName", "contains", row.EmployeeName), ("reviewerName", "contains", row.ReviewerName),
			("cycleName", "contains", "annual"), ("endsOn", "equals", $"{cycle.EndsOn:dd-MM-yyyy}"),
			("status", "equals", row.Status)
		})
		{
			var criteria = $"&sortBy={column}" + Filter(column, type, value);
			(await Read(criteria)).TotalCount.ShouldBe(column is "cycleName" or "endsOn" ? 1 : 2);
			(await resolver.GetFromJsonAsync<PagedResultDto<AppraisalSummaryDto>>(url + criteria))!.TotalCount.ShouldBe(0);
		}
		foreach (var column in new[] { "employeeName", "cycleName", "reviewerName" })
			(await Read(Filter(column, "contains", "nonexistent"))).TotalCount.ShouldBe(0);
		(await Read(Filter("status", "equals", "Resolved"))).TotalCount.ShouldBe(0);
		(await Read(Filter("endsOn", "before", $"{cycle.EndsOn:dd-MM-yyyy}"))).TotalCount.ShouldBe(1);
		await manager.GetAsync(url + "&sortBy=unknown").ShouldRejectAsync(AppraisalErrors.InvalidInput);
		await manager.GetAsync(url + Filter("endsOn", "equals", "invalid")).ShouldRejectAsync(AppraisalErrors.InvalidInput);
	}

	private static AppraisalCycleInput Cycle(School school) => new()
	{
		Name = "Term review", AcademicYearId = school.Year, StartsOn = school.Today.AddDays(-10), EndsOn = school.Today.AddDays(10),
		Criteria = [new("Teaching", "Classroom practice", 60), new("Assessment", null, 40)],
		Assignments = [new(school.Teacher.Staff, school.Mentor.Staff)]
	};

	private async Task<(School, Guid)> SetupAsync()
	{
		var school = await factory.SeedAsync();
		var resolverId = Guid.NewGuid();
		await factory.InAsync(school.Tenant, async services =>
		{
			await services.GetRequiredService<IIdentityUserRepository>()
				.InsertAsync(new IdentityUser(resolverId, "resolver", "resolver@example.test", school.Tenant), true);
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>()
				.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), school.Tenant, userId: resolverId, description: "Appraisal resolver"), true);
			var grants = services.GetRequiredService<IPermissionGrantRepository>();
			foreach (var (id, action) in new[]
			{
				(school.Teacher.User, Permissions.Self), (school.Mentor.User, Permissions.Review),
				(school.Mentor.User, Permissions.Manage), (school.Successor.User, Permissions.Manage),
				(school.Successor.User, Permissions.Resolve), (resolverId, Permissions.Resolve)
			})
				await grants.InsertAsync(new PermissionGrant(Guid.NewGuid(), action, "U", id.ToString(), school.Tenant), true);
		});
		return (school, resolverId);
	}

	private HttpClient AppraisalClient(School school, Guid user)
	{
		var client = CreateClientAs(user);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, school.Tenant.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "pilot-staff");
		return client;
	}

	private static async Task<PagedResultDto<AppraisalSummaryDto>> ListAsync(HttpClient client, School school) =>
		(await client.GetFromJsonAsync<PagedResultDto<AppraisalSummaryDto>>($"{Root}/reviews?academicYearId={school.Year}"))!;

	private static async Task PostAsync(HttpClient client, string path, object body, HttpStatusCode expected = HttpStatusCode.OK)
	{
		using var response = await client.PostAsJsonAsync(Root + path, body);
		response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
	}
}
