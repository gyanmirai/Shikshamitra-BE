using System.Linq;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Seeders;
using ShikshaMitra.Security.Permissions;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students;

public class StudentModuleVisibilityPermissionContract_Tests
{
	[Fact]
	public void House_management_registers_exactly_three_canonical_actions()
	{
		ShikshaMitraSubmodulePermissions.Students.Submodules.Count.ShouldBe(35);
		var actions = ShikshaMitraSubmodulePermissions.Students.Submodules.Values.SelectMany(item => item.Permissions).ToArray();
		actions.Length.ShouldBe(116);
		actions.Distinct().Count().ShouldBe(actions.Length);
		const string feature = "Students.Records.HouseManagement";
		ShikshaMitraSubmodulePermissions.Students.Submodules.ShouldContainKey(feature);
		var submodule = ShikshaMitraSubmodulePermissions.Students.Submodules[feature];
		submodule.Permissions.ShouldBe(new[] { feature + ".View", feature + ".Add", feature + ".Delete" });
		submodule.DisplayNames.Keys.ShouldBe(submodule.Permissions);
	}

	[Fact]
	public void Retired_records_policy_settings_have_no_action_visibility_or_denial_mapping()
	{
		const string oldFeature = "Students.Records.Settings";
		ShikshaMitraSubmodulePermissions.Students.Submodules.ShouldNotContainKey(oldFeature);
		ShikshaMitraSubModulePermissions.All.ShouldNotContain("ShikshaMitra.Module.Students.Records.Settings");
		foreach (var action in new[] { "View", "Add", "Delete", "Publish" })
		{
			var name = oldFeature + "." + action;
			NavigationVisibilityPrerequisites.GetPaths(name).ShouldBeEmpty();
			StudentPermissionCompatibility.GetCanonicalDenialNames(name).ShouldBeEmpty();
		}
	}

	[Fact]
	public void Student_Module_Should_Register_All_Top_Level_Visibility_Permissions()
	{
		var expected = new[]
		{
			ShikshaMitraSubModulePermissions.StudentDashboard,
			ShikshaMitraSubModulePermissions.Records,
			ShikshaMitraSubModulePermissions.Enrollment,
			ShikshaMitraSubModulePermissions.StudentOnboarding,
			ShikshaMitraSubModulePermissions.Attendance,
			ShikshaMitraSubModulePermissions.Notification
		};

		foreach (var permission in expected)
		{
			ShikshaMitraSubModulePermissions.All.ShouldContain(permission);
			ShikshaMitraSubModulePermissions.DisplayNames.ShouldContainKey(permission);
		}
	}

	[Fact]
	public void Admissions_Roles_Should_Receive_Admissions_And_Onboarding_Visibility()
	{
		var rolePermissions = RolePermissionSeederContributor.BuildRolePermissions();

		foreach (var roleName in new[] { "Admissions Receptionist", "Admissions Counselor", "Admissions Approver" })
		{
			rolePermissions[roleName].ShouldContain(ShikshaMitraSubModulePermissions.Enrollment);
			rolePermissions[roleName].ShouldContain(ShikshaMitraSubModulePermissions.StudentOnboarding);
		}
	}

	[Fact]
	public void Student_Submodules_Should_Expose_Only_Supported_View_Add_And_Delete_Actions()
	{
		foreach (var (submoduleName, submodule) in ShikshaMitraSubmodulePermissions.Students.Submodules)
		{
			if (submoduleName == "Students.Records.StudentList")
			{
				submodule.Permissions.Length.ShouldBe(18);
				submodule.Permissions.All(name => name.EndsWith(".View") || name.EndsWith(".Add") || name.EndsWith(".Delete")).ShouldBeTrue();
				submodule.Permissions.ShouldNotContain("Students.Records.Overrides.Delete");
				submodule.Permissions.ShouldNotContain("Students.Records.GuardianAccess.Delete");
				submodule.Permissions.ShouldNotContain("Students.Records.AppAccess.Delete");
			}
			else
			{
				var expected = submoduleName switch
				{
					"Students.Portal.ProfilePhoto" or "Students.Admissions.Reports" => new[] { $"{submoduleName}.View", $"{submoduleName}.Add" },
					"Students.Records.CertificateTemplates" => new[] { $"{submoduleName}.View", $"{submoduleName}.Add" },
					"Students.Records.Birthdays" => new[] { $"{submoduleName}.View", $"{submoduleName}.OfficeScope.View" },
					_ => new[] { $"{submoduleName}.View", $"{submoduleName}.Add", $"{submoduleName}.Delete" }
				};
				submodule.Permissions.ShouldBe(expected);
			}
			submodule.DisplayNames.Keys.ShouldBe(submodule.Permissions);
		}
	}

	[Fact]
	public void Portal_Photo_Adds_One_Feature_And_Two_Leaves_Without_Staff_Visibility()
	{
		ShikshaMitraSubmodulePermissions.Students.Submodules.Count.ShouldBe(35);
		ShikshaMitraSubmodulePermissions.Students.Submodules.Values.Sum(item => item.Permissions.Length).ShouldBe(116);
		ShikshaMitraSubmodulePermissions.Students.Portal_ProfilePhoto.All.ShouldBe(new[] {
			"Students.Portal.ProfilePhoto.View", "Students.Portal.ProfilePhoto.Add" });
		// Mobile Student profile is association-based; it has no configurable staff navigation flag.
		foreach (var action in ShikshaMitraSubmodulePermissions.Students.Portal_ProfilePhoto.All)
			NavigationVisibilityPrerequisites.GetPaths(action).ShouldBeEmpty();
	}

	[Fact]
	public void Admissions_reports_use_existing_admissions_visibility()
	{
		foreach (var action in ShikshaMitraSubmodulePermissions.Students.AdmissionReports.All)
			NavigationVisibilityPrerequisites.GetPaths(action).Single().ShouldBe(new[] {
				"ShikshaMitra.Module.Students", "ShikshaMitra.Module.Students.Enrollment" });
	}

	[Fact]
	public void Birthday_read_permissions_require_existing_student_and_records_visibility()
	{
		foreach (var action in new[] { "Students.Records.Birthdays.View", "Students.Records.Birthdays.OfficeScope.View" })
			NavigationVisibilityPrerequisites.GetPaths(action).Single().ShouldBe(new[] {
				"ShikshaMitra.Module.Students", "ShikshaMitra.Module.Students.Records" });
	}

	[Fact]
	public void App_access_uses_the_existing_student_records_visibility()
	{
		foreach (var action in ShikshaMitraSubmodulePermissions.Students.Records_AppAccess.All)
			NavigationVisibilityPrerequisites.GetPaths(action).Single().ShouldBe(new[] {
				"ShikshaMitra.Module.Students", "ShikshaMitra.Module.Students.Records" });
	}

	[Fact]
	public void Certificate_template_actions_use_student_records_visibility()
	{
		foreach (var action in ShikshaMitraSubmodulePermissions.Students.Records_CertificateTemplates.All)
			NavigationVisibilityPrerequisites.GetPaths(action).Single().ShouldBe(new[] {
				"ShikshaMitra.Module.Students", "ShikshaMitra.Module.Students.Records" });
	}

	[Fact]
	public void Sensitive_Student_Commands_Should_Use_Add_And_Removals_Should_Use_Delete()
	{
		ShikshaMitraSubmodulePermissions.Students.Admissions.Close.ShouldBe(ShikshaMitraSubmodulePermissions.Students.Admissions.Add);
		ShikshaMitraSubmodulePermissions.Students.Admissions.Archive.ShouldBe(ShikshaMitraSubmodulePermissions.Students.Admissions.Add);
		ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.Deactivate.ShouldBe(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.Add);
		ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Archive.ShouldBe(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Add);
		ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows.Archive.ShouldBe(ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows.Add);
		ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Cancel.ShouldBe(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Add);
		ShikshaMitraSubmodulePermissions.Students.AdmissionOffers.Withdraw.ShouldBe(ShikshaMitraSubmodulePermissions.Students.AdmissionOffers.Add);
		ShikshaMitraSubmodulePermissions.Students.AdmissionPayments.Reverse.ShouldBe(ShikshaMitraSubmodulePermissions.Students.AdmissionPayments.Add);
		ShikshaMitraSubmodulePermissions.Students.AdmissionSeats.Release.ShouldBe(ShikshaMitraSubmodulePermissions.Students.AdmissionSeats.Add);
		ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows.Approve.ShouldBe(ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows.Add);
		ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows.ManageGovernance.ShouldBe(ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows.Add);
		ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows.Rollback.ShouldBe(ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows.Add);
		ShikshaMitraSubmodulePermissions.Students.AdmissionAssessments.Waive.ShouldBe(ShikshaMitraSubmodulePermissions.Students.AdmissionAssessments.Add);
		ShikshaMitraSubmodulePermissions.Students.AdmissionDocuments.Waive.ShouldBe(ShikshaMitraSubmodulePermissions.Students.AdmissionDocuments.Add);
		ShikshaMitraSubmodulePermissions.Students.Records_Changes.Approve.ShouldBe(ShikshaMitraSubmodulePermissions.Students.Records_Changes.Add);
		ShikshaMitraSubmodulePermissions.Students.Records_Changes.Cancel.ShouldBe(ShikshaMitraSubmodulePermissions.Students.Records_Changes.Add);
		ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Apply.ShouldBe(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Add);
		ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Cancel.ShouldBe(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Add);
	}
}
