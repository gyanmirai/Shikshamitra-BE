using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Transport;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Transport;

[ApiController]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View)]
[Authorize(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.View)]
[Route("api/transport/student-profile")]
public class TransportStudentProfileController(ITransportStudentProfileAppService profileService,
	ITransportStudentDiscontinuationAppService discontinuation) : AbpController
{
	[HttpGet("{studentId:guid}")]
	public async Task<Result<TransportStudentProfileDto>> Get(Guid studentId, [FromQuery] Guid academicYearId) =>
		Result.Success(await profileService.GetAsync(studentId, academicYearId));

	[HttpPost("{studentId:guid}/discontinue/preview")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add)]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.StopOptionalService)]
	public async Task<Result<TransportDiscontinuationResult>> PreviewDiscontinuation(Guid studentId, [FromBody] TransportDiscontinuationInput input) =>
		Result.Success(await discontinuation.PreviewAsync(studentId, input));

	[HttpPost("{studentId:guid}/discontinue")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add)]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.StopOptionalService)]
	public async Task<Result<TransportDiscontinuationResult>> ConfirmDiscontinuation(Guid studentId, [FromBody] TransportDiscontinuationInput input) =>
		Result.Success(await discontinuation.ConfirmAsync(studentId, input));
}
