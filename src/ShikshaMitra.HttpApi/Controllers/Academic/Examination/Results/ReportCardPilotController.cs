using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using Volo.Abp;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation;

namespace ShikshaMitra.Controllers.Academic.Examination.Results;

[RemoteService(Name = "ShikshaMitra"), ApiController]
[Route("api/academics/results/report-card-pilot")]
[Authorize(Permission.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ReportCardPilotController(IExamResultAppService results) : ShikshaMitraController
{
    [HttpGet("demo")]
    public Task<ReportCardPilotDto> GetDemoAsync() => results.GetReportCardDemoAsync();

    [HttpPost("preview")]
    public Task<ReportCardPilotDto> PreviewAsync([FromBody] ReportCardPilotInput input) => results.PreviewReportCardAsync(input);

    [HttpGet("demo/pdf")]
    public async Task<IActionResult> DemoPdfAsync() =>
        File(await results.DownloadReportCardPdfAsync(null), "application/pdf", "report-card-demo.pdf");

    [HttpPost("pdf")]
    public async Task<IActionResult> PdfAsync([FromBody] ReportCardPilotInput input) =>
        File(await results.DownloadReportCardPdfAsync(input), "application/pdf", "report-card.pdf");
    [HttpPost("publish"), Authorize(Permission.Publish)]
    public Task<ReportCardPilotDto> PublishAsync([FromBody] PublishReportCardPilotInput input) => results.PublishReportCardAsync(input);
}
