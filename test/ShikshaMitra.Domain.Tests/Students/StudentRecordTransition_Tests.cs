using System;
using System.Text.Json;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Students;

public class StudentRecordTransition_Tests
{
	[Fact] public void Ordinary_transition_still_requires_a_real_source_enrollment()
	{
		Should.Throw<Exception>(() => new StudentRecordTransition(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty,
			"Withdraw", "Reviewed withdrawal", DateTime.UtcNow, "{}", "{}", null, StudentRecordsPolicy.Starter().ToJson(), "{}", Guid.NewGuid(), 0));
	}
	private static StudentRecordTransition Request(int stages = 2) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
		"Graduate", "Graduation confirmed", DateTime.UtcNow, "{}", "{}", null, StudentRecordsPolicy.Starter().ToJson(), "{}", Guid.NewGuid(), stages);
	[Fact] public void Approval_stages_cannot_be_skipped_or_self_approved()
	{
		var item = Request();
		Should.Throw<BusinessException>(() => item.Apply(null, "{}", DateTime.UtcNow));
		Should.Throw<BusinessException>(() => item.Approve(item.RequestedBy)).Code.ShouldBe("Students:Records:SelfApprovalDenied");
		item.Approve(Guid.NewGuid()); item.Status.ShouldBe("Submitted"); item.CurrentApprovalStage.ShouldBe(1);
		item.Approve(Guid.NewGuid()); item.Status.ShouldBe("Approved");
		item.Schedule(); item.Status.ShouldBe("Scheduled"); item.Apply(null, "{}", DateTime.UtcNow); item.Status.ShouldBe("Applied");
		Should.Throw<BusinessException>(() => item.Cancel());
	}
	[Fact] public void Failed_apply_requires_explicit_retry_and_preserves_request_snapshot()
	{
		var item = Request(0); var policy = item.PolicyJson;
		item.MarkException("Students:Records:AuthorityChanged"); item.Status.ShouldBe("Exception"); item.AppliedAt.ShouldBeNull();
		Should.Throw<BusinessException>(() => item.Apply(null, "{}", DateTime.UtcNow));
		item.Retry(); item.Status.ShouldBe("Approved"); item.PolicyJson.ShouldBe(policy); item.LastError.ShouldBeNull();
	}
	[Fact] public void Owner_roll_rules_resolve_by_real_target_path_without_admission_case()
	{
		var standard = Guid.NewGuid();
		var settings = new OnboardingRuleConfiguration(JsonSerializer.Serialize(new
		{
			readinessAccess = new { }, onboardingProfiles = Array.Empty<object>(), grNumber = new { configurations = Array.Empty<object>() }, divisionChange = new { configurations = Array.Empty<object>() },
			rollNumber = new { configurations = new object[] {
				new { id = "all", boardMode = "all", mediumMode = "all", stageMode = "all", classMode = "all", divisionMode = "all", numberingScope = "class-division", startingNumber = 1 },
				new { id = "target", boardMode = "all", mediumMode = "all", stageMode = "all", classMode = "selected", standardIds = new[] { standard }, divisionMode = "all", numberingScope = "class", startingNumber = 10, requireApproval = true }
			} }
		}));
		var rule = settings.ResolveRule("rollNumber", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), standard, Guid.NewGuid(), null, DateTime.UtcNow);
		rule.ShouldNotBeNull(); OnboardingRuleConfiguration.Text(rule!.Value, "id").ShouldBe("target");
		OnboardingRuleConfiguration.Number(rule.Value, "startingNumber").ShouldBe(10);
		OnboardingRuleConfiguration.Boolean(rule.Value, "requireApproval").ShouldBeTrue();
		var item = Request(0); item.ExtraProperties["OnboardingRollRule"] = rule.Value.GetRawText();
		item.Schedule(); item.GetOnboardingRollRule().ShouldNotBeNull().ShouldContain("target");
	}
	[Theory]
	[InlineData("Promote")]
	[InlineData("Repeat")]
	[InlineData("Hold")]
	[InlineData("Return")]
	public void Retired_outcomes_cannot_create_new_domain_transitions(string outcome)
	{
		Should.Throw<BusinessException>(() => new StudentRecordTransition(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
			outcome, "Retired outcome", DateTime.UtcNow, "{}", "{}", null, StudentRecordsPolicy.Starter().ToJson(), "{}", Guid.NewGuid(), 0))
			.Code.ShouldBe("Students:Records:InvalidTransition");
	}
}
