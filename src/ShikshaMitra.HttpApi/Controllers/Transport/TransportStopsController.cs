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
[Route("api/transport/stops")]
public class TransportStopsController(ITransportStopAppService stopAppService, ITransportAcademicScope academicScope) : AbpController
{
	[HttpGet]
	[Authorize(ShikshaMitraSubModulePermissions.StopManagement)]
	public async Task<Result<PagedResultDto<TransportStopDto>>> GetStops([FromQuery] TransportStopListRequestDto input)
	{
		var stops = await stopAppService.GetListAsync(input);
		return Result.Success(stops);
	}

	[HttpPost]
	[Authorize(ShikshaMitraSubModulePermissions.StopManagement)]
	public async Task<Result<TransportStopDto>> CreateStop(
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId,
		[FromBody] CreateUpdateTransportStopDto input)
	{
		var stop = await stopAppService.CreateAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(stop);
	}

	[HttpGet("zone-options")]
	[Authorize(ShikshaMitraSubModulePermissions.StopManagement)]
	public async Task<Result<List<string>>> GetZoneOptions([FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId) =>
		Result.Success(await stopAppService.GetZoneOptionsAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId)));

	[HttpGet("school-origin")]
	[Authorize(ShikshaMitraSubModulePermissions.StopManagement)]
	public async Task<Result<TransportStopSchoolOriginDto?>> GetSchoolOrigin([FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId) =>
		Result.Success(await stopAppService.GetSchoolOriginAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId)));

	[HttpGet("pricing-context")]
	[Authorize(ShikshaMitraSubModulePermissions.StopManagement)]
	public async Task<Result<TransportStopPricingContextDto>> GetPricingContext([FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId,
		[FromQuery] Guid? stopId) => Result.Success(await stopAppService.GetPricingContextAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), stopId));

	[HttpPut("{stopId}")]
	[Authorize(ShikshaMitraSubModulePermissions.StopManagement)]
	public async Task<Result<TransportStopDto>> UpdateStop(
		Guid stopId,
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId,
		[FromBody] CreateUpdateTransportStopDto input)
	{
		var stop = await stopAppService.UpdateAsync(stopId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(stop);
	}

	[HttpPut("{stopId}/status")]
	[Authorize(ShikshaMitraSubModulePermissions.StopManagement)]
	public async Task<Result<TransportStopDto>> ChangeStopStatus(
		Guid stopId,
		[FromQuery] Guid academicYearId, [FromQuery] Guid academicMediumId,
		[FromBody] ChangeTransportStatusDto input)
	{
		var stop = await stopAppService.ChangeStatusAsync(stopId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(stop);
	}
}
