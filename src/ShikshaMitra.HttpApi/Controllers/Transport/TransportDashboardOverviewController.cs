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
[Route("api/transport/dashboard/overview")]
public class TransportDashboardOverviewController(ITransportDashboardOverviewAppService dashboard) : AbpController
{
	[HttpGet]
	public async Task<Result<TransportDashboardOverviewDto>> GetOverview([FromQuery] Guid academicYearId,
		[FromQuery] Guid academicMediumId = default) =>
		Result.Success(await dashboard.GetOverviewAsync(academicMediumId, academicYearId));
}
