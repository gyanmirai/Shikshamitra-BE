using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.HttpApi.Controllers.Finance.Fees.Collections;

[Authorize]
[ApiController]
[Area("finance")]
[Route("api/fee-collections")]
public class FeeCollectionController : AbpControllerBase
{
    private IFeeCollectionAppService CollectionService => LazyServiceProvider.LazyGetRequiredService<IFeeCollectionAppService>();
    private IFeeWaiverAppService WaiverService => LazyServiceProvider.LazyGetRequiredService<IFeeWaiverAppService>();

    [HttpGet]
    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View)]
    [ProducesResponseType(typeof(PagedResultDto<FeeCollectionSummaryItemDto>), StatusCodes.Status200OK)]
    public Task<PagedResultDto<FeeCollectionSummaryItemDto>> GetSummaryAsync(
        [FromQuery] GetFeeCollectionSummaryInput input,
        CancellationToken cancellationToken)
        => CollectionService.GetSummaryAsync(input, cancellationToken);

    [HttpGet("export")]
    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View)]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> ExportAsync(
        [FromQuery] FeeCollectionExportRequestDto input,
        CancellationToken cancellationToken)
    {
        var bytes = await CollectionService.ExportAsync(input, cancellationToken);

        var isExcel   = input.Format == FeeCollectionExportFormat.Excel;
        var mimeType  = isExcel
            ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
            : "text/csv";
        var extension = isExcel ? "xlsx" : "csv";
        var fileName  = $"fee-collection-{DateTime.UtcNow:yyyyMMdd}.{extension}";

        return File(bytes, mimeType, fileName);
    }

    [HttpPost]
    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.Add)]
    [ProducesResponseType(typeof(CollectFeeOutput), StatusCodes.Status201Created)]
    public async Task<IActionResult> CollectFeeAsync([FromBody] CollectFeeInput input)
    {
        var result = await CollectionService.CollectFeeAsync(input);
        return CreatedAtAction(
            actionName: nameof(GetStudentFeeDetailsAsync),
            routeValues: new { studentId = result.StudentId },
            value: result);
    }

    [HttpPost("receipt-preview")]
    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.Add)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<List<FeeReceiptPreviewDto>> PreviewReceiptAsync(
        [FromBody] FeeReceiptPreviewInput input, CancellationToken cancellationToken)
        => CollectionService.PreviewReceiptAsync(input, cancellationToken);

    [HttpGet("{studentId:guid}/collect-form")]
    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View)]
    [ProducesResponseType(typeof(FeeCollectFormDto), StatusCodes.Status200OK)]
    public Task<FeeCollectFormDto> GetCollectFormAsync(
        [FromRoute] Guid studentId,
        [FromQuery] Guid academicYearId,
        CancellationToken cancellationToken)
        => CollectionService.GetCollectFormAsync(studentId, academicYearId, cancellationToken);

    [HttpGet("{studentId:guid}/fee-details")]
    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View)]
    [ProducesResponseType(typeof(StudentFeeDetailsDto), StatusCodes.Status200OK)]
    public Task<StudentFeeDetailsDto> GetStudentFeeDetailsAsync(
        [FromRoute] Guid studentId,
        [FromQuery] Guid academicYearId,
        CancellationToken cancellationToken)
        => CollectionService.GetStudentFeeDetailsAsync(studentId, academicYearId, cancellationToken);

    [HttpPost("waivers")]
    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.ApplyWaiver)]
    [ProducesResponseType(typeof(FeeWaiverResultDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> ApplyWaiverAsync([FromBody] ApplyFeeWaiverInput input)
    {
        var result = await WaiverService.ApplyAsync(input);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    // Use a distinct route so a client sending a partial amount cannot hit an older
    // server that accepts the request but silently applies the full balance.
    [HttpPost("waivers/with-amount")]
    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.ApplyWaiver)]
    [ProducesResponseType(typeof(FeeWaiverResultDto), StatusCodes.Status201Created)]
    public Task<IActionResult> ApplyWaiverAmountAsync([FromBody] ApplyFeeWaiverInput input)
        => input.Amount.HasValue
            ? ApplyWaiverAsync(input)
            : Task.FromResult<IActionResult>(BadRequest(new ProblemDetails { Detail = "Enter a waiver amount." }));
}
