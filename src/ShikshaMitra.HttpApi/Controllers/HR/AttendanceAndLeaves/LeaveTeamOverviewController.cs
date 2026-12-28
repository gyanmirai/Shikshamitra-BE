using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.AttendanceAndLeaves;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/leave-management/team-overview")]
[Authorize]
public class LeaveTeamOverviewController(ILeaveTeamOverviewAppService overview) : AbpControllerBase
{
	[HttpGet]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public virtual Task<LeaveTeamOverviewDto> GetAsync() => overview.GetAsync();
}
