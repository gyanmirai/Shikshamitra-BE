using System;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class PayrollApprovalSettings_Tests
{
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
