using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Threading;

namespace ShikshaMitra.Dashboard;

[Authorize(ShikshaMitraModulePermissions.Dashboard)]
[RemoteService(false)]
public class MainDashboardAppService(DashboardSummaryReader summaryReader, AdminPermissionAccess permissionRoles,
	ICancellationTokenProvider cancellation)
	: ApplicationService, IMainDashboardAppService
{
	public Task<DashboardSummaryDto> GetSummaryAsync(DashboardSummaryRequestDto input)
	{
		var token = cancellation.Token;
		token.ThrowIfCancellationRequested();
		var now = Clock.Now;
		return CurrentUser.Id is { } userId
			? permissionRoles.WithActiveRoleSnapshotAsync([userId], _ => summaryReader.GetSummaryAsync(input, now, token))
			: summaryReader.GetSummaryAsync(input, now, token);
	}

	public Task<List<DashboardWidgetMetadataDto>> GetWidgetMetadataAsync() =>
		Task.FromResult(DashboardWidgetCatalog.WidgetDefinitions
			.OrderBy(widget => widget.Key)
			.Select(widget => new DashboardWidgetMetadataDto
			{
				Id = widget.Key,
				Zone = widget.Value.Zone,
				DrilldownUrl = widget.Value.DrilldownUrl,
				RequiredPermissions = widget.Value.RequiredPermissions.OrderBy(permission => permission).ToList(),
				Owner = widget.Value.Owner
			})
			.ToList());
}
