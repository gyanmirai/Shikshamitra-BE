using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Students.Attendance;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.Attendance_Reports;

namespace ShikshaMitra.HttpApi.Controllers.Student.Attendance;

[ApiController]
[Authorize(P.View)]
[Route("api/students/attendance/reports")]
public class AttendanceRegisterExportsController(IAttendanceRegisterExportAppService reports) : AbpControllerBase
{
	[HttpPost("preview")]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public Task<AttendanceReportPreviewDto> Preview(AttendanceReportRequest input) => reports.PreviewAsync(input);

	[HttpGet("exports")]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public Task<PagedResultDto<AttendanceRegisterExportDto>> History([FromQuery] AttendanceRegisterExportHistoryInput input) => reports.GetListAsync(input);

	[HttpPost("exports")]
	[Authorize(P.Add)]
	public Task<AttendanceRegisterExportDto> Create(AttendanceRegisterExportInput input) => reports.CreateAsync(input);

	[HttpPost("exports/{id:guid}/cancel")]
	[Authorize(P.Add)]
	public Task<AttendanceRegisterExportDto> Cancel(Guid id) => reports.CancelAsync(id);

	[HttpGet("exports/{id:guid}/download")]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	[Authorize(P.Add)]
	public async Task<IActionResult> Download(Guid id)
	{
		var file = await reports.DownloadAsync(id);
		return File(file.Content, file.ContentType, file.FileName);
	}
}
