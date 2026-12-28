using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.PermissionManagement;
using Xunit;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Appraisal;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class AppraisalApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Invited_reviewer_can_only_contribute_once_without_access_to_assessment_or_reflection()
	{
		var (school, resolver) = await SetupAsync();
		await factory.InAsync(school.Tenant, async services =>
		{
			var grants = services.GetRequiredService<IPermissionGrantRepository>();
			await grants.InsertAsync(new PermissionGrant(Guid.NewGuid(), Permissions.Review, "U", school.Successor.User.ToString(), school.Tenant), true);
			await grants.InsertAsync(new PermissionGrant(Guid.NewGuid(), Permissions.Manage, "U", resolver.ToString(), school.Tenant), true);
		});
		using var manager = AppraisalClient(school, resolver);
		using var contributor = AppraisalClient(school, school.Successor.User);
		using var reviewer = AppraisalClient(school, school.Mentor.User);
		using var employee = AppraisalClient(school, school.Teacher.User);
		var cycle = Cycle(school);
		cycle.Assignments = [new(school.Teacher.Staff, school.Mentor.Staff, [new(school.Successor.Staff, "Peer")])];
		await PostAsync(manager, "/cycles", cycle);
		var item = (await ListAsync(contributor, school)).Items.Single();
		item.CanContribute.ShouldBeTrue();
		item.CanReassign.ShouldBeFalse();
		var path = $"/reviews/{item.Id}";
		await PostAsync(employee, path + "/reflect", new { expectedRevision = 1, reflection = "Private reflection" });
		var invite = await contributor.GetFromJsonAsync<AppraisalDetailDto>(Root + path);
		invite!.Reflection.ShouldBeNull();
		invite.IsContributorOnly.ShouldBeTrue();
		invite.History.ShouldBeEmpty();
		var notes = new { expectedRevision = 2, strengths = "Clear demonstration", suggestions = "Check for understanding" };
		await PostAsync(reviewer, path + "/contribute", notes, HttpStatusCode.Forbidden);
		await PostAsync(contributor, path + "/contribute", notes);
		await PostAsync(contributor, path + "/contribute", notes, HttpStatusCode.Forbidden);
		(await ListAsync(contributor, school)).TotalCount.ShouldBe(0);
		var detail = await reviewer.GetFromJsonAsync<AppraisalDetailDto>(Root + path);
		detail!.Contributions.Single().Relationship.ShouldBe("Peer");
		detail.Contributions.Single().Strengths.ShouldBe(notes.strengths);
		(await employee.GetFromJsonAsync<AppraisalDetailDto>(Root + path))!.Contributions.ShouldBeEmpty();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Approval_requires_distinct_managers_and_follow_up_is_private_until_publication()
	{
		var (school, second) = await SetupAsync();
		await factory.InAsync(school.Tenant, async services => await services.GetRequiredService<IPermissionGrantRepository>()
			.InsertAsync(new PermissionGrant(Guid.NewGuid(), Permissions.Manage, "U", second.ToString(), school.Tenant), true));
		using var manager = AppraisalClient(school, school.Successor.User);
		using var publisher = AppraisalClient(school, second);
		using var reviewer = AppraisalClient(school, school.Mentor.User);
		using var staff = AppraisalClient(school, school.Teacher.User);
		var cycle = Cycle(school);
		cycle.ApprovalLevels = 2;
		await PostAsync(manager, "/cycles", cycle);
		var path = $"/reviews/{(await ListAsync(staff, school)).Items.Single().Id}";
		await PostAsync(staff, path + "/reflect", new { expectedRevision = 1, reflection = "My reflection" });
		var plan = new AppraisalImprovementPlan("Formative assessment", "Weekly check", "Coaching", school.Today.AddDays(30));
		await PostAsync(reviewer, path + "/review", new
		{
			expectedRevision = 2, ratings = new[] { new AppraisalRating(4, "Lesson"), new AppraisalRating(3, "Log") },
			feedback = "Progress", developmentPlan = "Plan", improvementPlan = plan
		});
		(await staff.GetFromJsonAsync<AppraisalDetailDto>(Root + path))!.ImprovementPlan.ShouldBeNull();
		(await ListAsync(manager, school)).Items.Single().CanApprove.ShouldBeTrue();
		await PostAsync(manager, path + "/publish", new { expectedRevision = 3 }, HttpStatusCode.Conflict);
		await PostAsync(manager, path + "/approve", new { expectedRevision = 3, note = "Verified" });
		await using var notices = await factory.UseHrNotificationsAsync(school.Tenant);
		await PostAsync(manager, path + "/publish", new { expectedRevision = 4 }, HttpStatusCode.Forbidden);
		(await factory.ReadHrCapturesAsync(school: school.Tenant)).ShouldBeEmpty();
		await PostAsync(publisher, path + "/publish", new { expectedRevision = 4 });
		var notice = (await factory.ReadHrCapturesAsync(school: school.Tenant)).ShouldHaveSingleItem();
		notice.EventKey.ShouldBe(HrNotificationEventKeys.AppraisalPublished);
		notice.ActorId.ShouldBe(second);
		notice.Recipients.ShouldBe([school.Teacher.User]);
		var published = await staff.GetFromJsonAsync<AppraisalDetailDto>(Root + path);
		published!.ImprovementPlan.ShouldBe(plan);
		published.Approvals.ShouldBeEmpty();
		published.ApprovalsCompleted.ShouldBe(2);
		var progress = new { expectedRevision = 5, completed = false, note = "Coaching complete", nextDate = school.Today.AddDays(7) };
		await PostAsync(staff, path + "/follow-up", progress, HttpStatusCode.Forbidden);
		await PostAsync(reviewer, path + "/follow-up", progress);
		await PostAsync(manager, path + "/follow-up", new { expectedRevision = 6, completed = true, note = "Weekly check observed" });
		var final = await reviewer.GetFromJsonAsync<AppraisalDetailDto>(Root + path);
		final!.FollowUps.Length.ShouldBe(2);
		final.CanFollowUp.ShouldBeFalse();
	}
}
