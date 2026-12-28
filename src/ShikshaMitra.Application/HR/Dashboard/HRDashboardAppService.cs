using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.Permissions;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Dashboard;

[Authorize(ShikshaMitraSubmodulePermissions.HR.Dashboard.View)]
[RemoteService(false)]
public class HRDashboardAppService(
	HRDashboardOperationalReader operationalReader,
	AdminPermissionAccess permissionRoles)
	: ApplicationService, IHRDashboardAppService
{
	private HRDashboardPreviewService PreviewService => LazyServiceProvider.LazyGetRequiredService<HRDashboardPreviewService>();

	/// <summary>Every section checks permissions, so they share one live role read that ends with the request.</summary>
	public Task<HRDashboardOverviewDto> GetOverviewAsync(HRDashboardOverviewInput input) =>
		permissionRoles.WithPermissionRolesAsync(CurrentUser.Id, () => operationalReader.GetOverviewAsync(input));

	[Authorize(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View)]
	public Task<HRDashboardStaffPageDto> GetStaffAsync(HRDashboardStaffInput input) =>
		operationalReader.GetStaffAsync(input);

	public Task<HRDashboardPreviewDto> GetPreviewAsync(string dashboardKey) =>
		PreviewService.GetPreviewAsync(dashboardKey);

	public Task<HRDashboardPreviewDto> RefreshPreviewAsync(string dashboardKey) =>
		PreviewService.RefreshPreviewAsync(dashboardKey);

	[AllowAnonymous]
	public Task RefreshExistingPreviewsAsync() =>
		PreviewService.RefreshExistingPreviewsAsync();

	[AllowAnonymous]
	public Task ExecutePreviewRefreshAsync(HrDashboardPreviewRefreshJobArgs args) =>
		PreviewService.ExecutePreviewRefreshAsync(args);
}
