using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.AdmissionReports;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[ApiController]
[Authorize(P.View)]
[Route("api/student/enrollment/admissions/reports")]
public class AdmissionReportsController(IAdmissionReportAppService reports) : AbpController
{
	[HttpGet("options")]
	public async Task<Result<AdmissionReportOptionsDto>> Options([FromQuery] Guid academicYearId) =>
		Result.Success(await reports.GetOptionsAsync(academicYearId));

	[HttpGet("document-types")]
	public async Task<Result<string[]>> DocumentTypes([FromQuery] Guid academicYearId, [FromQuery] string documentSection) =>
		Result.Success(await reports.GetDocumentTypesAsync(academicYearId, documentSection));

	[HttpPost("preview")]
	public async Task<Result<AdmissionReportPreviewDto>> Preview(AdmissionReportInput input) =>
		Result.Success(await reports.PreviewAsync(input));

	[HttpPost("exports")]
	[Authorize(P.Add)]
	public async Task<Result<AdmissionReportJobDto>> Create(AdmissionReportInput input) =>
		Result.Success(await reports.CreateAsync(input));

	[HttpGet("exports")]
	public async Task<Result<PagedResultDto<AdmissionReportJobDto>>> History([FromQuery] AdmissionReportHistoryInput input) =>
		Result.Success(await reports.GetListAsync(input));

	[HttpGet("exports/{id:guid}/download")]
	[Authorize(P.Add)]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public async Task<IActionResult> Download(Guid id)
	{
		var file = await reports.DownloadAsync(id);
		return File(file.Content, file.ContentType, file.FileName);
	}
}
