using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Controllers.Academic.Examination.Results;
using Shouldly;
using Xunit;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation;

namespace ShikshaMitra.Academic.Examination;

public class ReportCardPilotContract_Tests
{
    [Fact]
    public void Pdf_exports_use_the_existing_result_view_permission_and_disable_caching()
    {
        var studentPdf = typeof(ExamResultController).GetMethod(nameof(ExamResultController.DownloadStudentResultPdfAsync))!;
        studentPdf.GetCustomAttribute<HttpGetAttribute>()!.Template.ShouldBe("student-details/pdf");
        studentPdf.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(Permission.View);
        studentPdf.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore.ShouldBeTrue();

        var cardPdf = typeof(ReportCardPilotController).GetMethod(nameof(ReportCardPilotController.PdfAsync))!;
        cardPdf.GetCustomAttribute<HttpPostAttribute>()!.Template.ShouldBe("pdf");
        typeof(ExamResultAppService).GetMethod(nameof(ExamResultAppService.DownloadReportCardPdfAsync))!
            .GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(Permission.View);
    }
    [Fact]
    public void Report_card_routes_require_view_and_publication_requires_the_exact_action_grant()
    {
        var controller = typeof(ReportCardPilotController);
        controller.GetCustomAttribute<RouteAttribute>()!.Template.ShouldBe("api/academics/results/report-card-pilot");
        controller.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(Permission.View);
        controller.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore.ShouldBeTrue();
        controller.GetMethod(nameof(ReportCardPilotController.GetDemoAsync))!
            .GetCustomAttribute<HttpGetAttribute>()!.Template.ShouldBe("demo");
        controller.GetMethod(nameof(ReportCardPilotController.PreviewAsync))!
            .GetCustomAttribute<HttpPostAttribute>()!.Template.ShouldBe("preview");
        var publish = controller.GetMethod(nameof(ReportCardPilotController.PublishAsync))!;
        publish.GetCustomAttribute<HttpPostAttribute>()!.Template.ShouldBe("publish");
        publish.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(Permission.Publish);
        typeof(ExamResultAppService).GetMethod(nameof(ExamResultAppService.PublishReportCardAsync))!
            .GetCustomAttributes<AuthorizeAttribute>().Select(attribute => attribute.Policy)
            .ShouldBe([Permission.View, Permission.Publish], ignoreOrder: true);
    }
}
