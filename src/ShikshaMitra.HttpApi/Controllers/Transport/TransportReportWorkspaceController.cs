using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Transport;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using T = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport;

namespace ShikshaMitra.Controllers.Transport;

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Authorize(T.Reports.View)]
[Route("api/transport/report-workspace")]
public class TransportReportWorkspaceController(ITransportReportWorkspaceAppService reports) : AbpController
{
	[HttpGet("options")]
	public async Task<Result<TransportReportOptionsDto>> Options([FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId = default) =>
		Result.Success(await reports.GetOptionsAsync(academicYearId, academicMediumId));

	[HttpPost("preview")]
	public async Task<Result<TransportReportPreviewDto>> Preview(TransportReportRequestDto input) =>
		Result.Success(await reports.PreviewAsync(input));

	[HttpPost("exports")]
	[Authorize(T.Reports.Add)]
	public async Task<Result<TransportReportJobDto>> Create(TransportReportRequestDto input) =>
		Result.Success(await reports.CreateAsync(input));

	[HttpGet("exports")]
	public async Task<Result<PagedResultDto<TransportReportJobDto>>> History([FromQuery] TransportReportHistoryInput input) =>
		Result.Success(await reports.GetListAsync(input));

	[HttpGet("exports/{id:guid}/download")]
	[Authorize(T.Reports.Add)]
	public async Task<IActionResult> Download(Guid id)
	{
		var file = await reports.DownloadAsync(id);
		return File(file.Content, file.ContentType, file.FileName);
	}
}
