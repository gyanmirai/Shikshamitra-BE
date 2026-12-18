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
[Authorize(ShikshaMitraSubmodulePermissions.Transport.Attendance.View)]
[Route("api/transport/attendance")]
public class TransportAttendanceController(ITransportAttendanceAppService attendance) : AbpController
{
	private const string Write = ShikshaMitraSubmodulePermissions.Transport.Attendance.Add;

	[HttpGet("years")]
	public async Task<Result<Guid[]>> GetYears() => Result.Success(await attendance.GetYearsAsync());

	[HttpGet]
	public async Task<Result<TransportAttendanceDayDto>> GetDay([FromQuery] TransportAttendanceScope input) =>
		Result.Success(await attendance.GetDayAsync(input));

	[HttpGet("{tripId:guid}")]
	public async Task<Result<TransportAttendanceDetailDto>> GetTrip([FromQuery] TransportAttendanceScope input, Guid tripId) =>
		Result.Success(await attendance.GetTripAsync(input, tripId));

	[HttpPost("{tripId:guid}/start")]
	[Authorize(Write)]
	public async Task<Result<TransportAttendanceDetailDto>> Start([FromQuery] TransportAttendanceScope input, Guid tripId) =>
		Result.Success(await attendance.StartAsync(input, tripId));

	[HttpPut("{tripId:guid}/mark")]
	[Authorize(Write)]
	public async Task<Result<TransportAttendanceDetailDto>> Mark([FromQuery] TransportAttendanceScope input, Guid tripId, MarkTransportAttendanceDto mark) =>
		Result.Success(await attendance.MarkAsync(input, tripId, mark));

	[HttpPost("{tripId:guid}/close")]
	[Authorize(Write)]
	public async Task<Result<TransportAttendanceDetailDto>> Close([FromQuery] TransportAttendanceScope input, Guid tripId, CloseTransportAttendanceDto close) =>
		Result.Success(await attendance.CloseAsync(input, tripId, close));
}
