using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Communication;

[Authorize]
[RemoteService(Name = "Default")]
[Area("app")]
[Route("api/app/communication-report")]
public class CommunicationReportController(ICommunicationReportAppService reports) : AbpController
{
	[HttpGet("options")]
	public Task<CommunicationReportOptions> GetOptionsAsync(Guid academicYearId) => reports.GetOptionsAsync(academicYearId);

	[HttpPost("preview")]
	public Task<CommunicationReportPreview> PreviewAsync(CommunicationReportRequest request) => reports.PreviewAsync(request);

	[HttpPost("exports")]
	public Task<CommunicationReportQueued> CreateExportAsync(CommunicationReportRequest request) => reports.CreateExportAsync(request);

	[HttpGet("exports")]
	public Task<IReadOnlyList<CommunicationReportExport>> GetExportsAsync(Guid academicYearId) => reports.GetExportsAsync(academicYearId);

	[HttpGet("exports/{jobId:guid}/download")]
	public async Task<IActionResult> DownloadAsync(Guid academicYearId, Guid jobId)
	{
		var file = await reports.DownloadAsync(academicYearId, jobId);
		return File(file.Bytes, file.ContentType, file.FileName);
	}
}
