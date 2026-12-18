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
[Authorize(ShikshaMitraSubModulePermissions.ApplicationManagement)]
[Route("api/transport/applications")]
public class TransportRequestStopOptionsController(ITransportRequestStopOptionsAppService service) : AbpController
{
	[HttpGet("stop-options")]
	public async Task<Result<PagedResultDto<TransportRequestStopOption>>> GetStopOptions(
		[FromQuery] TransportPagedRequestDto input) => Result.Success(await service.GetOptionsAsync(input));

	[HttpGet("nearby-stops")]
	public async Task<Result<List<TransportRequestNearbyStop>>> GetNearbyStops(
		[FromQuery] TransportRequestNearbyStopsInput input) => Result.Success(await service.GetNearbyAsync(input));
}
