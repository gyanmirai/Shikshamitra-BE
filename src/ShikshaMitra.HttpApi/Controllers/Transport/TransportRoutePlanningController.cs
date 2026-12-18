using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;

namespace ShikshaMitra.Transport;

[ApiController]
[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
[Route("api/transport/routes")]
public class TransportRoutePlanningController(ITransportRoutePlanningAppService planning, ITransportAcademicScope academicScope) : ControllerBase
{
	private const string EditPermission = ShikshaMitraSubmodulePermissions.Transport.RouteManagement.Add;

	[HttpPost("drafts")]
	[Authorize(EditPermission)]
	public async Task<Result<TransportRouteDto>> CreateRouteDraft([FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId, TransportRouteDraftDto input) =>
		Result.Success(await planning.CreateDraftAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input));

	[HttpPut("{routeId:guid}/draft-details")]
	[Authorize(EditPermission)]
	public async Task<Result<TransportRouteDto>> UpdateDraftDetails(Guid routeId, [FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId, TransportRouteDraftDto input) =>
		Result.Success(await planning.UpdateDraftDetailsAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input));

	[HttpGet("{routeId:guid}/planning")]
	public async Task<Result<TransportRoutePlanningDto>> GetPlanning(Guid routeId, [FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId) =>
		Result.Success(await planning.GetPlanningAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId)));

	[HttpPost("{routeId:guid}/publish")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.RouteManagement.Publish)]
	public async Task<Result<TransportRoutePlanningDto>> PublishRoute(Guid routeId, [FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId) =>
		Result.Success(await planning.PublishAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId)));

	[HttpPost("{routeId:guid}/scheduled-trips")]
	[Authorize(EditPermission)]
	public async Task<Result<TransportScheduledTripDto>> CreateTrip(Guid routeId, [FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId, SaveTransportScheduledTripDto input) =>
		Result.Success(await planning.SaveTripAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input));

	[HttpPut("{routeId:guid}/scheduled-trips/{tripId:guid}")]
	[Authorize(EditPermission)]
	public async Task<Result<TransportScheduledTripDto>> UpdateTrip(Guid routeId, Guid tripId, [FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId, SaveTransportScheduledTripDto input) =>
		Result.Success(await planning.SaveTripAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input, tripId));

	[HttpDelete("{routeId:guid}/scheduled-trips/{tripId:guid}")]
	[Authorize(EditPermission)]
	public async Task<IActionResult> DeleteDraftTrip(Guid routeId, Guid tripId, [FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId)
	{
		await planning.DeleteDraftTripAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), tripId);
		return NoContent();
	}

	[HttpGet("stop-options")]
	public async Task<Result<IReadOnlyList<TransportRouteStopOptionDto>>> GetStopOptions([FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId, [FromQuery] string? search) =>
		Result.Success(await planning.GetStopOptionsAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), search));

	[HttpGet("school-location")]
	[Authorize(EditPermission)]
	public async Task<Result<TransportStopSchoolOriginDto?>> GetSchoolLocation([FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId) =>
		Result.Success(await planning.GetSchoolLocationAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId)));
}
