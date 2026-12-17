using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Controllers.Academic.Curriculum;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.Curriculum;

public class LessonLogPeriodsContract_Tests
{
    [Fact]
    public void My_periods_uses_lesson_plan_view_at_both_boundaries()
    {
        var controller = typeof(LessonLogPeriodsController);
        var service = typeof(LessonLogPeriodsAppService);
        var action = controller.GetMethod(nameof(LessonLogPeriodsController.GetMyPeriodsAsync))!;
        var view = ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View;

        controller.GetCustomAttribute<RouteAttribute>()!.Template.ShouldBe("api/academic/curriculum/lesson-logs");
        action.GetCustomAttribute<HttpGetAttribute>()!.Template.ShouldBe("my-periods");
        controller.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(view);
        service.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(view);
        controller.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore.ShouldBeTrue();
    }

    [Fact]
    public void Saving_requires_lesson_plan_add_in_addition_to_the_existing_view_policy()
    {
        var controller = typeof(LessonLogPeriodsController);
        var action = controller.GetMethod(nameof(LessonLogPeriodsController.SaveAsync))!;
        var service = typeof(LessonLogPeriodsAppService);
        var save = service.GetMethod(nameof(LessonLogPeriodsAppService.SaveAsync))!;
        var add = ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add;

        action.GetCustomAttribute<HttpPostAttribute>().ShouldNotBeNull();
        action.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(add);
        save.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(add);
    }

    [Fact]
    public void Heatmap_uses_the_existing_lesson_plan_view_policy()
    {
        var controller = typeof(LessonLogPeriodsController);
        var action = controller.GetMethod(nameof(LessonLogPeriodsController.GetHeatmapAsync))!;
        var service = typeof(LessonLogHeatmapAppService);
        var view = ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View;

        action.GetCustomAttribute<HttpGetAttribute>()!.Template.ShouldBe("heatmap");
        controller.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(view);
        service.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(view);
        controller.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore.ShouldBeTrue();
    }
}
