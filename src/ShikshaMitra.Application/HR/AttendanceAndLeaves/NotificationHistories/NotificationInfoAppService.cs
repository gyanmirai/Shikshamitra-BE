using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.HR.Notification.View)]
public class NotificationInfoAppService(
	IRepository<NotificationInfo, Guid> repository,
	HrUserScopeAccessService userScopes)
	: ReadOnlyAppService<NotificationInfo, NotificationInfoDto, Guid, PagedAndSortedResultRequestDto>(repository),
		INotificationInfoAppService
{
	public override async Task<PagedResultDto<NotificationInfoDto>> GetListAsync(PagedAndSortedResultRequestDto input)
	{
		await EnsureSchoolWideAccessAsync();
		return await base.GetListAsync(input);
	}

	public override async Task<NotificationInfoDto> GetAsync(Guid id)
	{
		await EnsureSchoolWideAccessAsync();
		return await base.GetAsync(id);
	}

	private async Task EnsureSchoolWideAccessAsync()
	{
		// History has no employee or academic scope key, so narrower assignments cannot be applied.
		if (CurrentTenant.Id is not Guid tenantId || CurrentUser.Id is not Guid userId)
			throw new AbpAuthorizationException();

		var scope = await userScopes.GetUserScopeAsync(userId);
		if (scope.TenantId != tenantId || !HrUserScopeAccess.HasHrWideAccess(scope))
			throw new AbpAuthorizationException();
	}
}
