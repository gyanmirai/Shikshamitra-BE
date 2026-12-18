using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Transport;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Transport;

[ApiController]
[Authorize]
[Route("api/transport/routes")]
public class TransportRoutesController(ITransportRouteAppService routeAppService, ITransportAcademicScope academicScope) : AbpController
{
	[HttpGet]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<PagedResultDto<TransportRouteDto>>> GetRoutes([FromQuery] TransportRouteListRequestDto input)
	{
		var routes = await routeAppService.GetListAsync(input);
		return Result.Success(routes);
	}

	[HttpGet("{routeId}")]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<TransportRouteDto>> GetRoute(Guid routeId, [FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId)
	{
		var route = await routeAppService.GetAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId));
		return Result.Success(route);
	}

	[HttpPost]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<TransportRouteDto>> CreateRoute(
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId,
		[FromBody] CreateUpdateTransportRouteDto input)
	{
		var route = await routeAppService.CreateAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(route);
	}

	[HttpPut("{routeId}")]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<TransportRouteDto>> UpdateRoute(
		Guid routeId,
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId,
		[FromBody] CreateUpdateTransportRouteDto input)
	{
		var route = await routeAppService.UpdateAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(route);
	}

	[HttpGet("{routeId}/stops")]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<List<TransportRouteStopDto>>> GetRouteStops(Guid routeId, [FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId)
	{
		var stops = await routeAppService.GetStopsAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId));
		return Result.Success(stops);
	}

	[HttpPost("{routeId}/stops")]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<List<TransportRouteStopDto>>> AssignRouteStops(
		Guid routeId,
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId,
		[FromBody] AssignTransportRouteStopsDto input)
	{
		var stops = await routeAppService.AssignStopsAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(stops);
	}

	[HttpGet("{routeId}/pricing-distance")]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<TransportRouteStopDistanceDto?>> GetPricingDistance(Guid routeId,
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId, [FromQuery] Guid stopId) =>
		Result.Success(await routeAppService.GetPricingDistanceAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), stopId));

	[HttpPut("{routeId}/pricing-distance")]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<TransportRouteStopDistanceDto>> SavePricingDistance(Guid routeId,
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId, [FromQuery] Guid stopId,
		[FromBody] TransportRouteStopDistanceInputDto input) =>
		Result.Success(await routeAppService.SavePricingDistanceAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), stopId, input));

	[HttpPut("{routeId}/status")]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<TransportRouteDto>> ChangeRouteStatus(
		Guid routeId,
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId,
		[FromBody] ChangeTransportStatusDto input)
	{
		var route = await routeAppService.ChangeStatusAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(route);
	}

	[HttpGet("{routeId}/vehicle-assignment")]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<TransportRouteAssignmentDto?>> GetVehicleAssignment(Guid routeId, [FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId)
	{
		var assignment = await routeAppService.GetVehicleAssignmentAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId));
		return Result.Success(assignment);
	}

	[HttpPost("{routeId}/vehicle-assignment")]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<TransportRouteAssignmentDto>> AssignVehicle(
		Guid routeId,
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId,
		[FromBody] AssignTransportRouteVehicleDto input)
	{
		var assignment = await routeAppService.AssignVehicleAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(assignment);
	}

	[HttpDelete("{routeId}/vehicle-assignment")]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<IActionResult> DeleteVehicleAssignment(Guid routeId, [FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId)
	{
		await routeAppService.DeleteVehicleAssignmentAsync(routeId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId));
		return NoContent();
	}

	[HttpGet("{routeId}/vehicle-history")]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<PagedResultDto<TransportVehicleHistoryRowDto>>> GetVehicleHistory(
		Guid routeId,
		[FromQuery] TransportVehicleMaintenanceListRequestDto input)
	{
		var history = await routeAppService.GetVehicleHistoryAsync(routeId, input);
		return Result.Success(history);
	}

	[HttpGet("{routeId}/driver-conductor-history")]
	[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
	public async Task<Result<PagedResultDto<TransportVehicleHistoryRowDto>>> GetDriverConductorHistory(
		Guid routeId,
		[FromQuery] TransportVehicleMaintenanceListRequestDto input)
	{
		var history = await routeAppService.GetDriverConductorHistoryAsync(routeId, input);
		return Result.Success(history);
	}
}
