using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Dashboard;

[Authorize(ShikshaMitraSubmodulePermissions.HR.Dashboard.View)]
[RemoteService(false)]
public class HRDashboardAppService(
	HRDashboardOperationalReader operationalReader)
	: ApplicationService, IHRDashboardAppService
{
	// Preview generation has separate attendance and payroll dependencies.
	private HRDashboardPreviewService PreviewService => LazyServiceProvider.LazyGetRequiredService<HRDashboardPreviewService>();

	public Task<HRDashboardOverviewDto> GetOverviewAsync(HRDashboardOverviewInput input) =>
		operationalReader.GetOverviewAsync(input);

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
