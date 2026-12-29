using System;
using System.Linq;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.ProfessionalManagement;

public class StaffAppraisal_Tests
{
	private static readonly DateTimeOffset Now = new(2026, 10, 1, 18, 30, 0, TimeSpan.Zero);
	private readonly Guid _manager = Guid.NewGuid();
	private readonly Guid _staff = Guid.NewGuid();
	private readonly Guid _reviewer = Guid.NewGuid();

	private static AppraisalCycle Cycle(params AppraisalCriterion[] criteria) =>
		new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Term 1", new(2026, 6, 1), new(2026, 10, 31), criteria);

	private StaffAppraisal Launch(AppraisalCycle cycle) =>
		new(Guid.NewGuid(), cycle, Guid.NewGuid(), Guid.NewGuid(), _staff, _reviewer, _manager, Now);

	[Fact]
	public void Multi_level_approval_and_follow_up_require_distinct_signatures_and_current_revisions()
	{
		var cycle = Cycle(new AppraisalCriterion("Teaching", null, 100));
		var peer = new AppraisalInvitation(Guid.NewGuid(), Guid.NewGuid(), "Peer");
		StaffAppraisal Create(int levels, params AppraisalInvitation[] contributors) =>
			new(Guid.NewGuid(), cycle, Guid.NewGuid(), Guid.NewGuid(), _staff, _reviewer, _manager, Now, levels, contributors);
		Should.Throw<BusinessException>(() => Create(5));
		Should.Throw<BusinessException>(() => Create(2, peer, peer));
		Should.Throw<BusinessException>(() => Create(2, peer with { UserId = _staff }));
		var review = Create(3, peer);
		Should.Throw<BusinessException>(() => review.Reassign(Now, _manager, 1, peer.EmployeeId, peer.UserId, "Peer conflict"));
		review.Contribute(Now, peer.UserId, peer.EmployeeId, 1, "Clear", "More practice");
		Should.Throw<BusinessException>(() => review.Contribute(Now, peer.UserId, peer.EmployeeId, 2, "Again", "Again"));
		review.Reflect(Now, _staff, 2, "Reflection");
		review.Review(Now, _reviewer, 3, cycle, [new(4, "Evidence")], "Feedback", "Plan",
			new("Goal", "Success", "Support", cycle.EndsOn));
		Should.Throw<BusinessException>(() => review.Approve(Now, peer.UserId, 4, "Peer"));
		review.Approve(Now, _manager, 4, "Verified");
		Should.Throw<BusinessException>(() => review.Approve(Now, _manager, 5, "Repeat"));
		review.Approve(Now, Guid.NewGuid(), 5, "Confirmed");
		Should.Throw<BusinessException>(() => review.Publish(Now, _manager, 6));
		review.Publish(Now, Guid.NewGuid(), 6);
		review.Respond(Now, _staff, 7, true, "Clarification");
		Should.Throw<BusinessException>(() => review.FollowUp(new HrSchoolTime(Now, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")), _reviewer, 8, "Disputed", true, null));
		Should.Throw<BusinessException>(() => review.Resolve(Now, _manager, 8, cycle, "Earlier approver", null));
		review.Resolve(Now, Guid.NewGuid(), 8, cycle, "Resolved", null);
		Should.Throw<BusinessException>(() => review.FollowUp(new HrSchoolTime(Now, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")), _reviewer, 9, "Missing date", false, null));
		Should.Throw<BusinessException>(() => review.FollowUp(new HrSchoolTime(Now, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")), _reviewer, 9, "Today in India", false, new DateOnly(2026, 10, 2)));
		var completedAt = Now.AddHours(1);
		review.FollowUp(new HrSchoolTime(completedAt, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")), _reviewer, 9, "Complete", true, null);
		review.History()[^1].At.ShouldBe(completedAt);
		Should.Throw<BusinessException>(() => review.FollowUp(new HrSchoolTime(Now, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")), _reviewer, 10, "Reopen", false, DateOnly.MaxValue));
		review.NextFollowUp.ShouldBeNull();
		review.Revision.ShouldBe(10);
	}

	[Fact]
	public void Criteria_are_frozen_unique_and_require_a_complete_weight_budget()
	{
		Should.Throw<BusinessException>(() => Cycle());
		Should.Throw<BusinessException>(() => Cycle(new("Learning", null, 60), new(" learning ", null, 40)));
		Should.Throw<BusinessException>(() => Cycle(new("One", null, 55), new("Two", null, 46)));
		Should.Throw<BusinessException>(() => Cycle(new("One", null, 0), new("Two", null, 100)));
		AppraisalCriterion[] source = [new("ગુજરાતી", "Observation", 100)];
		var cycle = Cycle(source);
		source[0] = new("Different", null, 99);
		cycle.Criteria().Single().Name.ShouldBe("ગુજરાતી");
	}

	[Fact]
	public void Review_rejects_stale_partial_out_of_range_and_unsupported_scores()
	{
		var cycle = Cycle(new("Teaching", null, 75), new("Development", null, 25));
		var review = Launch(cycle);
		Should.Throw<BusinessException>(() => review.Publish(Now, _manager, 1));
		review.Reflect(Now, _staff, 1, "Reflection");
		Should.Throw<BusinessException>(() => review.Reflect(Now, _staff, 1, "Changed"));
		void Submit(AppraisalRating[] ratings) => review.Review(Now, _reviewer, 2, cycle, ratings, "Summary", "Training");
		Should.Throw<BusinessException>(() => Submit([new(3, "Observation")]));
		Should.Throw<BusinessException>(() => Submit([new(3, "Observation"), new(6, "Log")]));
		Should.Throw<BusinessException>(() => Submit([new(3, "Observation"), new(4, " ")]));
		review.Revision.ShouldBe(2);
		Submit([new(3, "Observation"), new(4, "Log")]);
		review.WeightedScore.ShouldBe(3.25m);
		review.Publish(Now, _manager, 3);
		Should.Throw<BusinessException>(() => review.Respond(Now, _staff, 4, true, " "));
		review.Respond(Now, _staff, 4, false, null);
		Should.Throw<BusinessException>(() => review.Resolve(Now, Guid.NewGuid(), 5, cycle, "Cannot resolve", null));
		review.Status.ShouldBe(AppraisalStatus.Acknowledged);
	}

	[Fact]
	public void Reassignment_retains_audit_and_corrections_preserve_the_original_evidence()
	{
		var cycle = Cycle(new AppraisalCriterion("Teaching", null, 100));
		var review = Launch(cycle);
		var successor = Guid.NewGuid();
		review.Reflect(Now, _staff, 1, "Reflection");
		Should.Throw<BusinessException>(() => review.Reassign(Now, _manager, 2, Guid.NewGuid(), _staff, "Same person"));
		review.Reassign(Now, _manager, 2, Guid.NewGuid(), successor, "Transfer");
		review.History()[0].ReviewerUserId.ShouldBe(_reviewer);
		review.History()[2].Reason.ShouldBe("Transfer");
		review.Review(Now, successor, 3, cycle, [new(3, "Lesson log")], "Feedback", "Plan");
		Should.Throw<BusinessException>(() => review.Reassign(Now, _manager, 4, Guid.NewGuid(), _reviewer, "Too late"));
		review.Publish(Now, _manager, 4);
		review.Respond(Now, _staff, 5, true, "Missing observation");
		review.Resolve(Now, Guid.NewGuid(), 6, cycle, "Observation accepted", [new(4, "Observed")]);
		review.WeightedScore.ShouldBe(4m);
		review.RatingsJson!.ShouldContain("Lesson log");
		review.CorrectedRatingsJson!.ShouldContain("Observed");
		review.History().Length.ShouldBe(7);
	}
}
