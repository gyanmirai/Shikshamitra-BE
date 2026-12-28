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

	[HttpGet("journey")]
	public async Task<Result<MobileTransportJourneyDto>> GetJourneyAsync(Guid studentId, [FromQuery] Guid? academicYearId,
		[FromQuery] DateOnly? date) => Result.Success(await service.GetJourneyAsync(studentId, academicYearId, date));

	[HttpGet("calendar")]
	public async Task<Result<MobileTransportCalendarDto>> GetCalendarAsync(Guid studentId, [FromQuery] Guid? academicYearId,
		[FromQuery] string month) => Result.Success(await service.GetCalendarAsync(studentId, academicYearId, month));
}
