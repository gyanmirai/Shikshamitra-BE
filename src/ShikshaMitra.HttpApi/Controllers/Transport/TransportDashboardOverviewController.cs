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
[Authorize(ShikshaMitraSubModulePermissions.TransportDashboard)]
[Route("api/transport/dashboard")]
public class TransportDashboardOverviewController(ITransportDashboardOverviewAppService dashboard) : AbpController
{
	[HttpGet("overview")]
	public async Task<Result<TransportDashboardOverviewDto>> GetOverview([FromQuery] Guid academicYearId,
		[FromQuery] Guid academicMediumId = default) =>
		Result.Success(await dashboard.GetOverviewAsync(academicMediumId, academicYearId));

	[HttpGet("today")]
	public async Task<Result<TransportDashboardOverviewDto>> GetToday([FromQuery] Guid academicYearId,
		[FromQuery] DateOnly? date = null, [FromQuery] Guid? routeId = null, [FromQuery] string? direction = null) =>
		Result.Success(await dashboard.GetTodayAsync(academicYearId, date, routeId, direction));

	[HttpGet("analytics")]
	public async Task<Result<TransportDashboardOverviewDto>> GetAnalytics([FromQuery] Guid academicYearId,
		[FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, [FromQuery] Guid? routeId = null,
		[FromQuery] string? direction = null) =>
		Result.Success(await dashboard.GetAnalyticsAsync(academicYearId, from, to, routeId, direction));
}
