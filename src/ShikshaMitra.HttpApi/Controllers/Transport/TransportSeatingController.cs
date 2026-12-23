using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Transport;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Transport;

[ApiController]
[Authorize(ShikshaMitraSubModulePermissions.ApplicationManagement)]
[Route("api/transport/seating")]
public class TransportSeatingController(ITransportSeatingAppService seating, ITransportAcademicScope scope) : AbpController
{
	[HttpGet("routes")]
	public async Task<Result<List<TransportSeatingRouteDto>>> GetRoutes(Guid academicYearId, Guid academicMediumId) =>
		Result.Success(await seating.GetRoutesAsync(await scope.ResolveYearIdAsync(academicYearId, academicMediumId)));

	[HttpGet("workspace")]
	public async Task<Result<TransportSeatingWorkspaceDto>> GetWorkspace(Guid academicYearId, Guid academicMediumId, Guid routeId, DateOnly effectiveDate) =>
		Result.Success(await seating.GetWorkspaceAsync(await scope.ResolveYearIdAsync(academicYearId, academicMediumId), routeId, effectiveDate));

	[HttpPut("assignment")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add)]
	public async Task<IActionResult> Change(Guid academicYearId, Guid academicMediumId, ChangeTransportSeatDto input)
	{
		await seating.ChangeAsync(await scope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return NoContent();
	}

	[HttpGet("history/{assignmentId:guid}")]
	public async Task<Result<List<TransportSeatHistoryDto>>> History(Guid academicYearId, Guid academicMediumId, Guid assignmentId) =>
		Result.Success(await seating.GetHistoryAsync(await scope.ResolveYearIdAsync(academicYearId, academicMediumId), assignmentId));
}
