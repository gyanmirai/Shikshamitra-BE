using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using Volo.Abp.AspNetCore.Mvc;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.Admissions;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[ApiController]
[Authorize]
[Route("api/student/enrollment/admissions/application-numbering")]
public class AdmissionApplicationNumberingController(IAdmissionApplicationNumberingAppService service) : AbpController
{
	[HttpGet]
	[Authorize(Permissions.View)]
	public async Task<Result<AdmissionApplicationNumberingDto>> Get([FromQuery] AdmissionReferenceKind kind = AdmissionReferenceKind.Application,
		[FromQuery] AdmissionNumberingScope? scope = null, [FromQuery] EducationBoardType? boardType = null, [FromQuery] Guid? academicYearId = null) =>
		Result.Success(await service.GetAsync(kind, scope, boardType, academicYearId));
	[HttpGet("history")]
	[Authorize(Permissions.View)]
	public async Task<Result<List<AdmissionApplicationNumberingHistoryDto>>> GetHistory([FromQuery] AdmissionReferenceKind kind = AdmissionReferenceKind.Application) => Result.Success(await service.GetHistoryAsync(kind));
	[HttpPut]
	[Authorize(Permissions.Add)]
	public async Task<Result<AdmissionApplicationNumberingDto>> Save([FromBody] SaveAdmissionApplicationNumberingDto input) => Result.Success(await service.SaveAsync(input));
	[HttpPost("preview")]
	[Authorize(Permissions.View)]
	public async Task<Result<AdmissionApplicationNumberPreviewDto>> Preview([FromBody] PreviewAdmissionApplicationNumberingDto input) => Result.Success(await service.PreviewAsync(input));
}
