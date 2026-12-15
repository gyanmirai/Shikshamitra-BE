using System;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.ProfessionalManagement;

public class TeacherPerformancePilot_Tests
{
	[Fact]
	public void Coaching_requires_agreement_and_preserves_a_shared_observation()
	{
		var plan = new TeacherGrowthPlan(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
		var date = new DateOnly(2026, 7, 1);
		Should.Throw<BusinessException>(() => plan.DraftObservation(1, "Context", "Strength", "Next", date));
		plan.Propose("Formative assessment", "Try an exit ticket", "", date);
		plan.Agree();
		plan.DraftObservation(1, "Maths", "Checked understanding", "Review answers", date);
		plan.ShareObservation(1);
		plan.ForgetUnsharedObservation();
		plan.ObservationContext.ShouldBe("Maths");
		Should.Throw<BusinessException>(() => plan.DraftObservation(2, "Changed", "Changed", "Changed", date));
		plan.ShareHandover(2, "Check the exit ticket outcomes");
		plan.RecordFollowUp(2, date, "Adjusted the next lesson");
		plan.Close(false, null);
		plan.Status.ShouldBe(TeacherGoalStatus.Completed);
	}

	[Fact]
	public void Prescribed_credit_does_not_fabricate_attendance_and_can_be_reversed()
	{
		var claim = new TeacherCpdClaim(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
		claim.Edit("Prescribed contribution", "School", null, new DateOnly(2026, 6, 1),
			TeacherCpdKind.PrescribedContribution, TeacherCpdMode.Contribution, null);
		claim.Submit();
		var verifier = Guid.NewGuid();
		var decision = claim.Decide(Guid.NewGuid(), verifier, DateTimeOffset.UtcNow, TeacherCpdStatus.Verified,
			null, 360, TeacherCpdChannel.SchoolComplex, TeacherCpdDomain.ProfessionalGrowth, "School CPD worksheet", "Completion verified", "OpaqueRef");
		decision.VerifiedAttendanceMinutes.ShouldBeNull();
		decision.CreditedMinutes.ShouldBe(360);
		var reversal = claim.Decide(Guid.NewGuid(), verifier, DateTimeOffset.UtcNow, TeacherCpdStatus.Reversed,
			null, 0, null, null, null, "Duplicate claim", null);
		reversal.SupersedesId.ShouldBe(decision.Id);
		reversal.CreditedMinutes.ShouldBe(0);
		decision.CreditedMinutes.ShouldBe(360);
	}

	[Fact]
	public void Attendance_credit_is_limited_to_verified_attendance()
	{
		var claim = new TeacherCpdClaim(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
		claim.Edit("Workshop", "School", null, new DateOnly(2026, 6, 1),
			TeacherCpdKind.Attendance, TeacherCpdMode.InPerson, 60);
		claim.Submit();
		Should.Throw<BusinessException>(() => claim.Decide(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow,
			TeacherCpdStatus.Verified, 45, 60, TeacherCpdChannel.SchoolComplex, TeacherCpdDomain.Ethics, "Worksheet", "Reviewed", null))
			.Code.ShouldBe(TeacherPilotErrors.InvalidInput);
		claim.Status.ShouldBe(TeacherCpdStatus.Submitted);
	}
}
