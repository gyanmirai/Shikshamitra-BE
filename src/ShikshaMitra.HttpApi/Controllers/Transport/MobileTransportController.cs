using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Transport;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.HttpApi.Controllers.Transport;

[ApiController, Authorize]
[Route("api/mobile/v1/students/{studentId:guid}/transport")]
public class MobileTransportController(IMobileTransportAppService service) : AbpController
{
	[HttpGet("context")]
	public async Task<Result<MobileTransportContextDto>> GetContextAsync(Guid studentId, [FromQuery] Guid? academicYearId) =>
		Result.Success(await service.GetContextAsync(studentId, academicYearId));

	[HttpGet("overview")]
	public async Task<Result<MobileTransportOverviewDto>> GetOverviewAsync(Guid studentId, [FromQuery] Guid? academicYearId) =>
		Result.Success(await service.GetOverviewAsync(studentId, academicYearId));

	[HttpGet("stops")]
	public async Task<Result<PagedResultDto<MobileTransportStopDto>>> GetStopsAsync(Guid studentId, [FromQuery] Guid? academicYearId,
		[FromQuery] string? query, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 20) =>
		Result.Success(await service.GetStopsAsync(studentId, academicYearId, query, pageNumber, pageSize));

	[HttpGet("nearby-stops")]
	public async Task<Result<List<TransportRequestNearbyStop>>> GetNearbyStopsAsync(Guid studentId, [FromQuery] Guid? academicYearId,
		[FromQuery] string? placeId, [FromQuery] decimal? latitude, [FromQuery] decimal? longitude) =>
		Result.Success(await service.GetNearbyStopsAsync(studentId, academicYearId, placeId, latitude, longitude));

	[HttpGet("route-options")]
	public async Task<Result<List<MobileTransportRouteOptionDto>>> GetRouteOptionsAsync(Guid studentId, [FromQuery] Guid? academicYearId,
		[FromQuery(Name = "service")] string serviceType = "Both", [FromQuery] Guid? pickupStopId = null, [FromQuery] Guid? dropStopId = null,
		[FromQuery] DateOnly? startDate = null) =>
		Result.Success(await service.GetRouteOptionsAsync(studentId, academicYearId, serviceType, pickupStopId, dropStopId, startDate));

	[HttpGet("requests")]
	public async Task<Result<PagedResultDto<MobileTransportRequestDto>>> GetRequestsAsync(Guid studentId, [FromQuery] Guid? academicYearId,
		[FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 20) =>
		Result.Success(await service.GetRequestsAsync(studentId, academicYearId, pageNumber, pageSize));

	[HttpGet("requests/{id:guid}")]
	public async Task<Result<MobileTransportRequestDto>> GetRequestAsync(Guid studentId, Guid id, [FromQuery] Guid? academicYearId) =>
		Result.Success(await service.GetRequestAsync(studentId, academicYearId, id));

	[HttpPost("requests")]
	public async Task<Result<MobileTransportRequestDto>> CreateRequestAsync(Guid studentId, [FromBody] MobileTransportRequestInput input,
		[FromQuery] Guid? academicYearId) => Result.Success(await service.CreateRequestAsync(studentId, academicYearId, input));

	[HttpPost("requests/{id:guid}/withdraw")]
	public async Task<Result<MobileTransportRequestDto>> WithdrawAsync(Guid studentId, Guid id, [FromQuery] Guid? academicYearId) =>
		Result.Success(await service.WithdrawAsync(studentId, academicYearId, id));

	[HttpGet("journey")]
	public async Task<Result<MobileTransportJourneyDto>> GetJourneyAsync(Guid studentId, [FromQuery] Guid? academicYearId,
		[FromQuery] DateOnly? date) => Result.Success(await service.GetJourneyAsync(studentId, academicYearId, date));

	[HttpGet("calendar")]
	public async Task<Result<MobileTransportCalendarDto>> GetCalendarAsync(Guid studentId, [FromQuery] Guid? academicYearId,
		[FromQuery] string month) => Result.Success(await service.GetCalendarAsync(studentId, academicYearId, month));
}
