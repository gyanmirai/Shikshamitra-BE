using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Controllers.Academic.Examination.Settings;
using Shouldly;
using Xunit;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics.Examination_SettingsReportCardTemplates;

namespace ShikshaMitra.Academic.Examination;

public class ReportCardTemplateContract_Tests
{
	[Fact]
	public void Reads_require_view_and_both_commands_require_view_and_manage()
	{
		var controller = typeof(ReportCardTemplateController);
		controller.GetCustomAttribute<RouteAttribute>()!.Template.ShouldBe("api/academics/report-card-templates/{standardId:guid}");
		controller.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(Permission.View);
		controller.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore.ShouldBeTrue();
		controller.GetMethod(nameof(ReportCardTemplateController.GetAsync))!.GetCustomAttribute<HttpGetAttribute>().ShouldNotBeNull();
		controller.GetMethod(nameof(ReportCardTemplateController.SaveDraftAsync))!
			.GetCustomAttribute<HttpPutAttribute>()!.Template.ShouldBe("draft");
		controller.GetMethod(nameof(ReportCardTemplateController.ActivateAsync))!
			.GetCustomAttribute<HttpPostAttribute>()!.Template.ShouldBe("activate");
		foreach (var method in new[] { nameof(ReportCardTemplateController.SaveDraftAsync), nameof(ReportCardTemplateController.ActivateAsync) })
		{
			controller.GetMethod(method)!.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(Permission.Manage);
			typeof(ReportCardTemplateAppService).GetMethod(method)!.GetCustomAttributes<AuthorizeAttribute>().Select(policy => policy.Policy)
				.ShouldBe([Permission.View, Permission.Manage], ignoreOrder: true);
		}
	}
}
