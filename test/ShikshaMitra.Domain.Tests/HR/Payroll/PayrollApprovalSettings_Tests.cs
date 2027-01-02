using System;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class PayrollApprovalSettings_Tests
{
	[Theory]
	[InlineData(true, true)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public void Self_assigned_or_legacy_self_finalization_batches_can_only_be_withdrawn_from_finalization(
		bool selfAssigned, bool legacyFlag)
	{
		var submitter = Guid.NewGuid();
		var approver = selfAssigned ? submitter : Guid.NewGuid();
		var batch = Batch(submitter, approver, legacyFlag);
		Should.Throw<BusinessException>(() => batch.Resolve(1, PayrollSubmission.Finalized,
			DateTime.UtcNow, "finalize", approver)).Code.ShouldBe("PAYROLL_APPROVER_UNAVAILABLE");
		batch.State.ShouldBe(PayrollSubmission.Pending);
		batch.Resolve(1, PayrollSubmission.Withdrawn, DateTime.UtcNow, "withdraw", submitter);
		batch.State.ShouldBe(PayrollSubmission.Withdrawn);
	}

	[Fact]
	public void Only_the_assigned_independent_approver_can_finalize_once()
	{
		var submitter = Guid.NewGuid();
		var approver = Guid.NewGuid();
		var batch = Batch(submitter, approver, false);
		foreach (var actor in new Guid?[] { null, Guid.Empty, submitter, Guid.NewGuid() })
			Should.Throw<BusinessException>(() => batch.Resolve(1, PayrollSubmission.Finalized,
				DateTime.UtcNow, "finalize", actor)).Code.ShouldBe("PAYROLL_APPROVER_UNAVAILABLE");
		batch.Resolve(1, PayrollSubmission.Finalized, DateTime.UtcNow, "finalize", approver);
		batch.State.ShouldBe(PayrollSubmission.Finalized);
		Should.Throw<BusinessException>(() => batch.Resolve(1, PayrollSubmission.Finalized,
			DateTime.UtcNow, "finalize", approver)).Code.ShouldBe("PAYROLL_SUBMISSION_VERSION_CONFLICT");
	}

	private static PayrollSubmission Batch(Guid submitter, Guid approver, bool self) =>
		new(Guid.NewGuid(), Guid.NewGuid(), null, "2026-12", Guid.NewGuid(), Guid.NewGuid(), submitter,
			approver, self, 1, null, 500m, 1, DateTime.UtcNow);

	private static readonly string Routes = $$"""[{"StageId":"{{Guid.NewGuid()}}","RoleId":"{{Guid.NewGuid()}}"}]""";

	[Fact]
	public void Switching_workflows_changes_the_whole_policy_in_one_version()
	{
		var principal = Guid.NewGuid();
		var alternate = Guid.NewGuid();
		var settings = new PayrollApprovalSettings(Guid.NewGuid());
		settings.ConfigureWorkflow(PayrollApprovalSettings.Active, principal, alternate, true, null);
		settings.Version.ShouldBe(1);
		settings.AllowSelfFinalization.ShouldBeTrue();

		settings.ConfigureWorkflow(PayrollApprovalSettings.Combined, principal, alternate, false, Routes);
		settings.Version.ShouldBe(2);
		settings.ApproverId.ShouldBe(principal);
		settings.AlternateApproverId.ShouldBe(alternate);
		settings.SectionRoutesJson.ShouldBe(Routes);
		settings.AllowSelfFinalization.ShouldBeFalse();

		settings.ConfigureWorkflow(PayrollApprovalSettings.SectionReview, null, null, false, Routes);
		settings.ApproverId.ShouldBeNull();
		settings.AlternateApproverId.ShouldBeNull();
		settings.ConfigureWorkflow(PayrollApprovalSettings.Legacy, null, null, false, null);
		settings.SectionRoutesJson.ShouldBeNull();
		settings.Version.ShouldBe(4);
	}

	[Fact]
	public void Paused_combined_approval_cannot_be_bypassed_through_older_settings_operations()
	{
		var principal = Guid.NewGuid();
		var settings = new PayrollApprovalSettings(Guid.NewGuid());
		settings.ConfigureWorkflow(PayrollApprovalSettings.Combined, principal, null, false, Routes);
		settings.Transition("pause");
		settings.IsPaused.ShouldBeTrue();
		Should.Throw<BusinessException>(() => settings.Configure(principal, true));
		Should.Throw<BusinessException>(() => settings.ConfigureSections(Routes));
		Should.Throw<BusinessException>(() => settings.ConfigureWorkflow(PayrollApprovalSettings.Legacy, null, null, false, null))
			.Code.ShouldBe("PAYROLL_WORKFLOW_PAUSED");
		settings.Version.ShouldBe(2);
		settings.ConfigureWorkflow(PayrollApprovalSettings.Combined, principal, Guid.NewGuid(), false, Routes);
		settings.Mode.ShouldBe(PayrollApprovalSettings.CombinedPaused);
		settings.Transition("resume");
		settings.Mode.ShouldBe(PayrollApprovalSettings.Combined);
		settings.IsPaused.ShouldBeFalse();
	}

	[Fact]
	public void Invalid_policy_combinations_leave_the_previous_version_unchanged()
	{
		var settings = new PayrollApprovalSettings(Guid.NewGuid());
		var principal = Guid.NewGuid();
		settings.ConfigureWorkflow(PayrollApprovalSettings.Active, principal, null, false, null);
		Should.Throw<BusinessException>(() => settings.ConfigureWorkflow(PayrollApprovalSettings.Combined, principal, null, true, Routes));
		Should.Throw<BusinessException>(() => settings.ConfigureWorkflow(PayrollApprovalSettings.Combined, null, null, false, Routes));
		Should.Throw<BusinessException>(() => settings.ConfigureWorkflow(PayrollApprovalSettings.Combined, principal, null, false, null));
		Should.Throw<BusinessException>(() => settings.ConfigureWorkflow(PayrollApprovalSettings.Active, principal, principal, false, null));
		Should.Throw<BusinessException>(() => settings.ConfigureWorkflow(PayrollApprovalSettings.Legacy, principal, null, false, null));
		Should.Throw<BusinessException>(() => settings.ConfigureWorkflow(PayrollApprovalSettings.Legacy, null, null, false, Routes));
		Should.Throw<BusinessException>(() => settings.ConfigureWorkflow("invalid", null, null, false, null));
		settings.Version.ShouldBe(1);
		settings.Mode.ShouldBe(PayrollApprovalSettings.Active);
		settings.ApproverId.ShouldBe(principal);
	}
}
