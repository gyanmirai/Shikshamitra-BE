using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Transport;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Content;

namespace ShikshaMitra.Controllers.Transport;

[ApiController]
[Authorize]
[Route("api/transport/staff")]
public class TransportStaffController(
	ITransportStaffAppService staffAppService,
	ITransportStaffDocumentsAppService documents, ITransportAcademicScope academicScope) : AbpController
{
	[HttpGet]
	[Authorize(ShikshaMitraSubModulePermissions.TransportStaffManagement)]
	public async Task<Result<PagedResultDto<TransportStaffDto>>> GetStaff([FromQuery] TransportStaffListRequestDto input)
	{
		var staff = await staffAppService.GetListAsync(input);
		return Result.Success(staff);
	}

	[HttpGet("options")]
	[Authorize(ShikshaMitraSubModulePermissions.TransportStaffManagement)]
	public async Task<Result<List<TransportOptionDto>>> GetStaffOptions([FromQuery] TransportStaffOptionsRequestDto input)
	{
		var options = await staffAppService.GetOptionsAsync(input);
		return Result.Success(options);
	}

	[HttpGet("employees")]
	[Authorize(ShikshaMitraSubModulePermissions.TransportStaffManagement)]
	public async Task<Result<PagedResultDto<TransportOptionDto>>> GetEmployeeOptions([FromQuery] TransportStaffEmployeeSearchDto input) =>
		Result.Success(await staffAppService.GetEmployeeOptionsAsync(input));

	[HttpGet("employee-documents")]
	[Authorize(ShikshaMitraSubModulePermissions.TransportStaffManagement)]
	public async Task<Result<TransportStaffDocumentChecklistDto>> GetEmployeeDocuments([FromQuery] TransportStaffDocumentRequestDto input) =>
		Result.Success(await documents.GetChecklistAsync(input));

	[HttpPost("employee-documents")]
	[Consumes("multipart/form-data")]
	[RequestSizeLimit(ITransportStaffDocumentsAppService.MaxFileSizeBytes + (1024 * 1024))]
	[Authorize(ShikshaMitraSubModulePermissions.TransportStaffManagement)]
	public async Task<Result<TransportStaffDocumentChecklistDto>> UploadEmployeeDocument(
		[FromQuery] TransportStaffDocumentRequestDto input,
		[FromForm] Guid documentTypeId,
		[FromForm] IFormFile? file,
		CancellationToken cancellationToken)
	{
		if (file is null || file.Length <= 0 || file.Length > ITransportStaffDocumentsAppService.MaxFileSizeBytes)
			throw new BusinessException(TransportErrorCodes.StaffDocumentFileInvalid);

		using var content = new RemoteStreamContent(file.OpenReadStream(), file.FileName, file.ContentType, file.Length);
		return Result.Success(await documents.UploadAsync(input, documentTypeId, content, cancellationToken));
	}

	[HttpGet("employee-documents/{documentTypeId:guid}/file")]
	[Authorize(ShikshaMitraSubModulePermissions.TransportStaffManagement)]
	public async Task<FileContentResult> DownloadEmployeeDocument(
		[FromQuery] TransportStaffDocumentRequestDto input, Guid documentTypeId)
	{
		var document = await documents.DownloadAsync(input, documentTypeId);
		Response.Headers.CacheControl = "no-store";
		Response.Headers.XContentTypeOptions = "nosniff";
		return File(document.Content, document.ContentType, document.FileName);
	}

	[HttpGet("{staffId}")]
	[Authorize(ShikshaMitraSubModulePermissions.TransportStaffManagement)]
	public async Task<Result<TransportStaffDto>> GetStaffById(Guid staffId, [FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId)
	{
		var staff = await staffAppService.GetAsync(staffId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId));
		return Result.Success(staff);
	}

	[HttpPost]
	[Authorize(ShikshaMitraSubModulePermissions.TransportStaffManagement)]
	public async Task<Result<TransportStaffDto>> CreateStaff(
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId,
		[FromBody] CreateUpdateTransportStaffDto input)
	{
		var staff = await staffAppService.CreateAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(staff);
	}

	[HttpPut("{staffId}")]
	[Authorize(ShikshaMitraSubModulePermissions.TransportStaffManagement)]
	public async Task<Result<TransportStaffDto>> UpdateStaff(
		Guid staffId,
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId,
		[FromBody] CreateUpdateTransportStaffDto input)
	{
		var staff = await staffAppService.UpdateAsync(staffId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(staff);
	}

	[HttpPut("{staffId}/status")]
	[Authorize(ShikshaMitraSubModulePermissions.TransportStaffManagement)]
	public async Task<Result<TransportStaffDto>> ChangeStaffStatus(
		Guid staffId,
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId,
		[FromBody] ChangeTransportStaffStatusDto input)
	{
		var staff = await staffAppService.ChangeStatusAsync(staffId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(staff);
	}
}
