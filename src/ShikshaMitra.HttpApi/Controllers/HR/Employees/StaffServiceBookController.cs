using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Controllers.HR.Employees;

[Route("api/employees/{employeeId:guid}/service-book")]
[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class StaffServiceBookController(IStaffServiceBookAppService service) : AbpControllerBase
{
	[HttpGet("/api/hr/staff-service-book/probation")]
	public Task<StaffProbationDuePage> ProbationAsync([Range(0, 100000)] int offset = 0) =>
		service.GetProbationDueAsync(offset);

	[HttpGet]
	public Task<StaffServiceBookDto> GetAsync(Guid employeeId, [Range(0, 100000)] int offset = 0) =>
		service.GetBookAsync(employeeId, offset);

	[HttpPost("milestones")]
	[DisableAuditing]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	public Task<StaffServiceEventDto> RecordAsync(Guid employeeId, [FromBody, Required] RecordStaffServiceEventRequest input) =>
		service.RecordAsync(employeeId, input);

	[HttpGet("versions/{documentId:guid}")]
	public Task<IReadOnlyList<StaffDocumentVersionDto>> VersionsAsync(Guid employeeId, Guid documentId) =>
		service.GetVersionsAsync(employeeId, documentId);

	[HttpGet("documents")]
	public Task<IReadOnlyList<StaffServiceDocumentDto>> DocumentsAsync(Guid employeeId) =>
		service.GetDocumentsAsync(employeeId);

	[HttpGet("evidence/{versionId:guid}")]
	public async Task<IActionResult> DownloadAsync(Guid employeeId, Guid versionId)
	{
		var document = await service.DownloadEvidenceAsync(employeeId, versionId);
		Response.Headers["X-Content-Type-Options"] = "nosniff";
		return File(document.Content, document.ContentType, document.FileName);
	}

	[HttpGet("clearance")]
	public Task<StaffServiceBookClearanceDto> ClearanceAsync(Guid employeeId) =>
		service.GetClearanceAsync(employeeId);

	[HttpGet("inspection")]
	public async Task<IActionResult> InspectionAsync(Guid employeeId, [Range(0, 100000)] int offset = 0)
	{
		return File(await service.GetInspectionAsync(employeeId, offset), "application/pdf", "staff-service-summary.pdf");
	}
}
