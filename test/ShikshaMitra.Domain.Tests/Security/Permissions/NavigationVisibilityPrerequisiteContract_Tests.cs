using ShikshaMitra.Constants.Permissions;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Security.Permissions;

public class NavigationVisibilityPrerequisiteContract_Tests
{
	[Fact]
	public void Transport_report_actions_require_transport_and_reports_visibility()
	{
		foreach (var action in ShikshaMitraSubmodulePermissions.Transport.Reports.All)
		{
			var paths = NavigationVisibilityPrerequisites.GetPaths(action);
			paths.Length.ShouldBe(1);
			paths[0].ShouldBe(new[] { ShikshaMitraModulePermissions.Transport, ShikshaMitraSubModulePermissions.TransportReports });
		}
	}

	[Theory]
	[InlineData("View")]
	[InlineData("Add")]
	[InlineData("Delete")]
	public void Fee_adjustment_actions_require_finance_and_fees_visibility(string action)
	{
		var paths = NavigationVisibilityPrerequisites.GetPaths($"Finance.Fees.Adjustment.{action}");
		paths.Length.ShouldBe(1);
		paths[0].ShouldBe(new[] { "ShikshaMitra.Module.Finance", "ShikshaMitra.Module.Finance.Fees" });
	}

	[Theory]
	[InlineData("View")]
	[InlineData("Add")]
	[InlineData("Delete")]
	public void House_management_actions_require_existing_student_and_records_visibility(string action)
	{
		var paths = NavigationVisibilityPrerequisites.GetPaths($"Students.Records.HouseManagement.{action}");
		paths.Length.ShouldBe(1);
		paths[0].ShouldBe(new[] { "ShikshaMitra.Module.Students", "ShikshaMitra.Module.Students.Records" });
	}

	[Theory]
	[InlineData("AnnouncementType")]
	[InlineData("EventType")]
	[InlineData("MeetingType")]
	public void Communication_settings_register_independent_actions_with_existing_visibility(string feature)
	{
		var prefix = $"Communication.Settings.{feature}";
		var actionNames = new[] { $"{prefix}.View", $"{prefix}.Add", $"{prefix}.Delete" };
		ShikshaMitraSubmodulePermissions.Communication.Submodules.ShouldContainKey(prefix);
		var submodule = ShikshaMitraSubmodulePermissions.Communication.Submodules[prefix];
		submodule.Permissions.ShouldBe(actionNames);

		foreach (var action in actionNames)
		{
			submodule.DisplayNames[action].ShouldBe($"Permission:{action}");
			var paths = NavigationVisibilityPrerequisites.GetPaths(action);
			paths.Length.ShouldBe(1);
			paths[0].ShouldBe(new[] { "ShikshaMitra.Module.Communication", "ShikshaMitra.Module.Communication.Settings" });
		}
	}

	[Theory]
	[InlineData("HolidayType")]
	[InlineData("Priority")]
	public void Retired_communication_settings_are_not_registered(string feature)
	{
		var prefix = $"Communication.Settings.{feature}";
		ShikshaMitraSubmodulePermissions.Communication.Submodules.ShouldNotContainKey(prefix);
	}

	[Fact]
	public void Employee_actions_require_module_and_feature_visibility()
	{
		var paths = NavigationVisibilityPrerequisites.GetPaths("HR.Employee.EmployeeList.Edit");
		paths.Length.ShouldBe(1);
		paths[0].ShouldBe(new[] { "ShikshaMitra.Module.HR", "ShikshaMitra.Module.HR.Employee" });
	}

	[Fact]
	public void Institute_setup_action_children_are_distinct_from_exact_visibility_flags()
	{
		const string feature = "ShikshaMitra.Module.InstituteSetup.RoomManagement.Room";
		NavigationVisibilityPrerequisites.GetPaths(feature).ShouldBeEmpty();
		var paths = NavigationVisibilityPrerequisites.GetPaths(feature + ".View");
		paths.Length.ShouldBe(1);
		paths[0].ShouldBe(new[] { "ShikshaMitra.Module.InstituteSetup", "ShikshaMitra.Module.InstituteSetup.RoomManagement", feature });
	}

	[Fact]
	public void Alternative_navigation_paths_remain_separate()
	{
		var paths = NavigationVisibilityPrerequisites.GetPaths("Academics.CurriculumManagement.Settings.SubjectCreation.View");
		paths.Length.ShouldBe(2);
		paths.ShouldContain(path => path.Length == 1 && path[0] == "ShikshaMitra.Module.Academics");
		paths.ShouldContain(path => path.Length == 3 && path[2] == "ShikshaMitra.Module.Academics.Curriculum.Settings");
	}

	[Theory]
	[InlineData("View")]
	[InlineData("Manage")]
	public void Report_card_template_actions_require_examination_settings_visibility(string action)
	{
		var paths = NavigationVisibilityPrerequisites.GetPaths($"Academics.Examination.Settings.ReportCardTemplates.{action}");
		paths.Length.ShouldBe(1);
		paths[0].ShouldBe(new[] { "ShikshaMitra.Module.Academics", "ShikshaMitra.Module.Academics.Examination",
			"ShikshaMitra.Module.Academics.Examination.Settings" });
	}

	[Theory]
	[InlineData("HR.Employee.EmployeeListExtra.Edit")]
	[InlineData("Unknown.Future.Permission")]
	[InlineData("hr.employee.employeelist.edit")]
	[InlineData("AbpTenantManagement.Tenants.Create")]
	public void Unmapped_names_do_not_gain_guessed_prerequisites(string name) =>
		NavigationVisibilityPrerequisites.GetPaths(name).ShouldBeEmpty();
}
