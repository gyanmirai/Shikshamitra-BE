using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Controllers.Academic.Examination.Results;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.Examination;

public class ExamProgressContract_Tests
{
    [Fact]
    public void Subject_progress_is_opt_in_on_the_existing_protected_readiness_route()
    {
        var controller = typeof(ExamResultController);
        var action = controller.GetMethod(nameof(ExamResultController.GetReadinessAsync))!;
        var service = typeof(ExamResultAppService).GetMethods()
            .Single(method => method.Name == nameof(ExamResultAppService.GetReadinessAsync));
        var view = ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View;

        controller.GetCustomAttribute<RouteAttribute>()!.Template.ShouldBe("api/academics/results");
        action.GetCustomAttribute<HttpGetAttribute>()!.Template.ShouldBe("readiness");
        action.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(view);
        service.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(view);
        var option = action.GetParameters().Single(parameter => parameter.Name == "includeSubjectProgress");
        option.GetCustomAttribute<FromQueryAttribute>().ShouldNotBeNull();
        option.DefaultValue.ShouldBe(false);
    }
}
