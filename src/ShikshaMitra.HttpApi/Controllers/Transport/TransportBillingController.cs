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
[Route("api/transport")]
public class TransportBillingController(ITransportBillingAppService billingAppService, ITransportAcademicScope academicScope) : AbpController
{
	[HttpGet("zones-areas")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_ZoneAreaConfiguration.View)]
	public async Task<Result<List<TransportZoneAreaDto>>> GetZoneAreas([FromQuery] Guid? academicYearId, [FromQuery] Guid academicMediumId = default)
	{
		var rows = await billingAppService.GetZoneAreasAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId));
		return Result.Success(rows);
	}

	[HttpPost("zones-areas")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_ZoneAreaConfiguration.Add)]
	public async Task<Result<TransportZoneAreaDto>> CreateZoneArea(
		[FromQuery] Guid? academicYearId,
		[FromBody] CreateUpdateTransportZoneAreaDto input, [FromQuery] Guid academicMediumId = default)
	{
		var row = await billingAppService.CreateZoneAreaAsync(await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(row);
	}

	[HttpPut("zones-areas/{zoneAreaId}")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_ZoneAreaConfiguration.Add)]
	public async Task<Result<TransportZoneAreaDto>> UpdateZoneArea(
		Guid zoneAreaId,
		[FromQuery] Guid? academicYearId,
		[FromBody] CreateUpdateTransportZoneAreaDto input, [FromQuery] Guid academicMediumId = default)
	{
		var row = await billingAppService.UpdateZoneAreaAsync(zoneAreaId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), input);
		return Result.Success(row);
	}

	[HttpDelete("zones-areas/{zoneAreaId}")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_ZoneAreaConfiguration.Delete)]
	public async Task<IActionResult> DeleteZoneArea(Guid zoneAreaId, [FromQuery] Guid? academicYearId, [FromQuery] Guid academicMediumId = default, [FromQuery] string? concurrencyStamp = null)
	{
		await billingAppService.DeleteZoneAreaAsync(zoneAreaId, await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId), concurrencyStamp);
		return NoContent();
	}

	[HttpGet("fees/runs")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.View)]
	public async Task<Result<PagedResultDto<TransportFeeRunDto>>> GetFeeRuns(
		[FromQuery] TransportFeeRunListRequestDto input)
	{
		var runs = await billingAppService.GetRunsAsync(input);
		return Result.Success(runs);
	}

	[HttpGet("fees/runs/{runId}")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.View)]
	public async Task<Result<TransportFeeRunDto>> GetFeeRun(Guid runId, [FromQuery] Guid academicMediumId)
	{
		var run = await billingAppService.GetRunAsync(runId, academicMediumId);
		return Result.Success(run);
	}

	[HttpGet("fees/dues")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.View)]
	public async Task<Result<PagedResultDto<TransportFeeDueDto>>> GetDues(
		[FromQuery] TransportFeeDueListRequestDto input)
	{
		var dues = await billingAppService.GetDuesAsync(input);
		return Result.Success(dues);
	}

	[HttpGet("members/{memberId}/dues")]
	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.View)]
	public async Task<Result<PagedResultDto<TransportFeeDueDto>>> GetMemberDues(
		Guid memberId,
		[FromQuery] TransportMemberDueListRequestDto input)
	{
		var dues = await billingAppService.GetMemberDuesAsync(memberId, input);
		return Result.Success(dues);
	}
}
