using System;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Policies;

public class HrPolicyAssignmentFingerprint_Tests
{
	[Fact]
	public void Review_is_specific_to_the_school_actor_and_proposed_policy_terms()
	{
		var tenantId = Guid.NewGuid();
		var actorId = Guid.NewGuid();
		var target = Guid.NewGuid().ToString("D");
		var input = new CreateUpdateHrPolicyAssignmentDto
		{
			LeavePolicyId = Guid.NewGuid(), PayrollPolicyId = Guid.NewGuid(), AttendancePolicyId = Guid.NewGuid(),
			EffectiveFrom = new DateTime(2026, 4, 1), AssignmentReason = "Reviewed"
		};
		string Review(Guid tenant, Guid user) => HrPolicyImpactFingerprintBuilder.BuildAssignment(
			tenant, user, "update", HrPolicyAssignmentTargetType.Employee, target, input, null);

		var reviewed = Review(tenantId, actorId);
		Review(Guid.NewGuid(), actorId).ShouldNotBe(reviewed);
		Review(tenantId, Guid.NewGuid()).ShouldNotBe(reviewed);

		input.ConfirmationToken = "ignored";
		input.EffectiveFrom = DateTime.SpecifyKind(input.EffectiveFrom, DateTimeKind.Utc);
		input.AssignmentReason = " Reviewed ";
		Review(tenantId, actorId).ShouldBe(reviewed);
		input.EffectiveTo = new DateTime(2027, 3, 31);
		Review(tenantId, actorId).ShouldNotBe(reviewed);
		input.EffectiveTo = null;
		input.Priority++;
		Review(tenantId, actorId).ShouldNotBe(reviewed);
		input.Priority--;
		input.LeavePolicyId = Guid.NewGuid();
		Review(tenantId, actorId).ShouldNotBe(reviewed);
	}
}
