using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.HR.Notification.View)]
public class NotificationInfoAppService(
	IRepository<NotificationInfo, Guid> repository,
	HrNotificationAccess access)
	: ReadOnlyAppService<NotificationInfo, NotificationInfoDto, Guid, PagedAndSortedResultRequestDto>(repository),
		INotificationInfoAppService
{
	public override async Task<PagedResultDto<NotificationInfoDto>> GetListAsync(PagedAndSortedResultRequestDto input)
	{
		await access.RequireSchoolAsync();
		return await base.GetListAsync(input);
	}

	public override async Task<NotificationInfoDto> GetAsync(Guid id)
	{
		await access.RequireSchoolAsync();
		return await base.GetAsync(id);
	}
}
