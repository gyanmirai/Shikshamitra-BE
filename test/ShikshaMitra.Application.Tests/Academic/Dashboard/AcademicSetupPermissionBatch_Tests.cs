using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Academic.Setup;
using ShikshaMitra.Constants.Permissions;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Xunit;

namespace ShikshaMitra.Academic.Dashboard;

public class AcademicSetupPermissionBatch_Tests
{
	private const string SubjectsView = ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_SettingsSubjectCreation.View;
	private const string SubjectsManage = ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_SettingsSubjectCreation.Add;
	private const string RubricsManage = ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_SettingsRubricConfig.Add;

	[Fact]
	public async Task Read_permissions_batches_distinct_checks_and_requires_view_for_management()
	{
		var (access, batches) = CreateAccess(SubjectsView, SubjectsManage, RubricsManage);

		var rows = await access.ReadPermissionsAsync();

		rows.Count.ShouldBe(9);
		rows.Single(row => row.Key == "subjects").CanManage.ShouldBeTrue();
		rows.Single(row => row.Key == "rubrics").CanView.ShouldBeFalse();
		rows.Single(row => row.Key == "rubrics").CanManage.ShouldBeFalse();
		var names = batches.ShouldHaveSingleItem();
		names.Length.ShouldBe(names.Distinct(StringComparer.Ordinal).Count());
		names.ShouldContain(RubricsManage);
	}

	[Fact]
	public async Task Welcome_requires_a_view_grant_and_does_not_check_management_permissions()
	{
		var (access, batches) = CreateAccess(RubricsManage);

		await Should.ThrowAsync<AbpAuthorizationException>(() => access.RequireVisitPermissionAsync("welcome"));

		var names = batches.ShouldHaveSingleItem();
		names.Length.ShouldBe(9);
		names.ShouldContain(SubjectsView);
		names.ShouldNotContain(RubricsManage);
	}

	private static (AcademicSetupAccess Access, List<string[]> Batches) CreateAccess(params string[] granted)
	{
		var permissions = Substitute.For<IPermissionChecker>();
		var batches = new List<string[]>();
		permissions.IsGrantedAsync(Arg.Any<string>()).Returns(call => granted.Contains(call.Arg<string>(), StringComparer.Ordinal));
		permissions.IsGrantedAsync(Arg.Any<string[]>()).Returns(call =>
		{
			var names = call.Arg<string[]>();
			batches.Add(names);
			var result = new MultiplePermissionGrantResult(names);
			foreach (var name in names)
				result.Result[name] = granted.Contains(name, StringComparer.Ordinal) ? PermissionGrantResult.Granted : PermissionGrantResult.Prohibited;
			return Task.FromResult(result);
		});
		return (new AcademicSetupAccess(null!, null!, null!, null!, null!, null!, null!, permissions), batches);
	}
}
