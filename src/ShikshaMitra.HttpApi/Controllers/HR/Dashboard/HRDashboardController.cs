using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Dashboard;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Dashboard;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/hr/dashboard")]
[Authorize]
public class HRDashboardController : AbpControllerBase
{
	// Each service brings its own readers, so a request builds only the one it uses.
	private IHRDashboardAppService DashboardAppService => LazyServiceProvider.LazyGetRequiredService<IHRDashboardAppService>();
	private IHRAttendanceDashboardAppService AttendanceDashboard => LazyServiceProvider.LazyGetRequiredService<IHRAttendanceDashboardAppService>();

	[HttpGet("attendance")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_Dashboard.View)]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public virtual Task<HRAttendanceDashboardDto> GetAttendanceAsync([FromQuery] string? date) =>
		AttendanceDashboard.GetAsync(date);

	[HttpGet("overview")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Dashboard.View)]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public virtual Task<HRDashboardOverviewDto> GetOverviewAsync([FromQuery] HRDashboardOverviewInput input) =>
		DashboardAppService.GetOverviewAsync(input);

	[HttpGet("staff")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Dashboard.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View)]
	public virtual Task<HRDashboardStaffPageDto> GetStaffAsync([FromQuery] HRDashboardStaffInput input) =>
		DashboardAppService.GetStaffAsync(input);

	[HttpGet("previews/{dashboardKey}")]
	[ProducesResponseType(typeof(HRDashboardPreviewDto), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	[ProducesResponseType(StatusCodes.Status403Forbidden)]
	public virtual async Task<HRDashboardPreviewDto> GetPreviewAsync([FromRoute] string dashboardKey)
	{
		return await DashboardAppService.GetPreviewAsync(dashboardKey);
	}

	[HttpPost("previews/{dashboardKey}/refresh")]
	[ProducesResponseType(typeof(HRDashboardPreviewDto), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	[ProducesResponseType(StatusCodes.Status403Forbidden)]
	public virtual async Task<HRDashboardPreviewDto> RefreshPreviewAsync([FromRoute] string dashboardKey)
	{
		return await DashboardAppService.RefreshPreviewAsync(dashboardKey);
	}
}
