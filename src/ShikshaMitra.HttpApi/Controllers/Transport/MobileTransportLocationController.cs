using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Transport;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.HttpApi.Controllers.Transport;

[ApiController, Authorize]
[Route("api/mobile/v1/students/{studentId:guid}/transport/locations")]
public class MobileTransportLocationController(IMobileTransportLocationAppService service) : AbpController
{
	[HttpGet("search")]
	public async Task<Result<MobileTransportPlaceSearchDto>> SearchAsync(Guid studentId, [FromQuery] string query,
		[FromQuery] Guid sessionToken, [FromQuery] Guid? academicYearId, CancellationToken cancellationToken) =>
		Result.Success(await service.SearchAsync(studentId, academicYearId, query, sessionToken, cancellationToken));

	[HttpGet("details")]
	public async Task<Result<MobileTransportPlaceDetailDto>> GetDetailsAsync(Guid studentId, [FromQuery] string placeId,
		[FromQuery] Guid sessionToken, [FromQuery] Guid? academicYearId, CancellationToken cancellationToken) =>
		Result.Success(await service.GetDetailsAsync(studentId, academicYearId, placeId, sessionToken, cancellationToken));
}
