using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Notification;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

[RemoteService(false)]
[Authorize(Permission.View)]
public class AutomatedNotificationsAppService(IAutomatedNotificationsRepository repository, HrNotificationAccess access) :
	CrudAppService<AutomatedNotificationsSettings, AutomatedNotificationsSettingsDto, Guid,
		PagedAndSortedResultRequestDto, AutomatedNotificationsSettingsDto>(repository),
	IAutomatedNotificationsAppService
{
	public override async Task<PagedResultDto<AutomatedNotificationsSettingsDto>> GetListAsync(PagedAndSortedResultRequestDto input)
	{
		await access.RequireSchoolAsync();
		return await base.GetListAsync(input);
	}

	public override async Task<AutomatedNotificationsSettingsDto> GetAsync(Guid id)
	{
		await access.RequireSchoolAsync();
		return await base.GetAsync(id);
	}

	[Authorize(Permission.Add)]
	public override async Task<AutomatedNotificationsSettingsDto> CreateAsync(AutomatedNotificationsSettingsDto input)
	{
		await access.RequireSchoolAsync();
		input.Id = Guid.Empty;
		return await base.CreateAsync(input);
	}

	[Authorize(Permission.Add)]
	public override async Task<AutomatedNotificationsSettingsDto> UpdateAsync(Guid id, AutomatedNotificationsSettingsDto input)
	{
		await access.RequireSchoolAsync();
		input.Id = id;
		return await base.UpdateAsync(id, input);
	}

	[Authorize(Permission.Delete)]
	public override async Task DeleteAsync(Guid id)
	{
		await access.RequireSchoolAsync();
		await base.DeleteAsync(id);
	}
}
