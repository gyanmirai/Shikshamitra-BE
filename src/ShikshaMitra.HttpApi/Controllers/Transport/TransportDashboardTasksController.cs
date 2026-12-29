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
[Route("api/transport/dashboard/tasks")]
public class TransportDashboardTasksController(ITransportDashboardTasksAppService tasks) : AbpController
{
	[HttpGet]
	public async Task<Result<TransportDashboardTasksDto>> GetAsync([FromQuery] TransportDashboardTaskInput input) =>
		Result.Success(await tasks.GetAsync(input));

	[HttpGet("{queue}")]
	public async Task<Result<TransportDashboardTaskPageDto>> GetQueueAsync(string queue, [FromQuery] TransportDashboardTaskPageInput input) =>
		Result.Success(await tasks.GetQueueAsync(queue, input));
}
