using System.Reflection;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Controllers.Academic.Dashboard;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.Dashboard;

public class AcademicInsightsAttentionContract_Tests
{
    [Fact]
    public void Class_overview_has_the_dashboard_permission_and_disables_response_caching()
    {
        var action = typeof(AcademicInsightsController).GetMethod(nameof(AcademicInsightsController.GetClassOverviewAsync))!;
        var service = typeof(AcademicInsightsAppService).GetMethod(nameof(AcademicInsightsAppService.GetClassOverviewAsync))!;
        var view = ShikshaMitraSubmodulePermissions.Academics.Dashboard.View;
        action.GetCustomAttribute<HttpGetAttribute>()!.Template.ShouldBe("class-overview");
        action.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(view);
        action.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore.ShouldBeTrue();
        service.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(view);
    }

    [Fact]
    public void Weekly_teaching_has_both_permissions_and_disables_response_caching()
    {
        var action = typeof(AcademicInsightsController).GetMethod(nameof(AcademicInsightsController.GetTeachingWeekAsync))!;
        var service = typeof(AcademicInsightsAppService).GetMethod(nameof(AcademicInsightsAppService.GetTeachingWeekAsync))!;
        string[] permissions = [ShikshaMitraSubmodulePermissions.Academics.Dashboard.View,
            ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View];
        action.GetCustomAttribute<HttpGetAttribute>()!.Template.ShouldBe("teaching-week");
        action.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore.ShouldBeTrue();
        action.GetCustomAttributes<AuthorizeAttribute>().Select(attribute => attribute.Policy).ShouldBe(permissions, ignoreOrder: true);
        service.GetCustomAttributes<AuthorizeAttribute>().Select(attribute => attribute.Policy).ShouldBe(permissions, ignoreOrder: true);
    }

    [Fact]
    public void Attention_has_a_staff_dashboard_permission_on_both_boundaries()
    {
        var controller = typeof(AcademicInsightsController);
        var action = controller.GetMethod(nameof(AcademicInsightsController.GetAttentionAsync))!;
        var service = typeof(AcademicInsightsAppService).GetMethod(nameof(AcademicInsightsAppService.GetAttentionAsync))!;
        var view = ShikshaMitraSubmodulePermissions.Academics.Dashboard.View;

        controller.GetCustomAttribute<RouteAttribute>()!.Template.ShouldBe("api/academic/dashboard/insights");
        action.GetCustomAttribute<HttpGetAttribute>()!.Template.ShouldBe("attention");
        action.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(view);
        service.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(view);
        action.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore.ShouldBeTrue();
    }
}
