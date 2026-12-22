using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.SettingManagement;
using HRPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.HR.Employees.Onboarding;

[RemoteService(false)]
[Authorize(HRPermissions.Notification.View)]
[Authorize(HRPermissions.Employee_EmployeeOnboarding.View)]
public class InvitationIntroductionAppService(ISettingManager settings, HrNotificationAccess access)
	: ApplicationService, IInvitationIntroductionAppService
{
	public async Task<InvitationIntroductionDto> GetAsync()
	{
		var tenant = await access.RequireSchoolAsync();
		return new()
		{
			Introduction = await settings.GetOrNullForTenantAsync(
				InvitationSettingDefinitionProvider.Introduction, tenant, fallback: false) ?? string.Empty
		};
	}

	[Authorize(HRPermissions.Notification.Add)]
	[Authorize(HRPermissions.Employee_EmployeeOnboarding.Edit)]
	public async Task<InvitationIntroductionDto> SaveAsync(InvitationIntroductionDto input)
	{
		var tenant = await access.RequireSchoolAsync();
		var message = input.Introduction.Trim();
		await settings.SetForTenantAsync(tenant, InvitationSettingDefinitionProvider.Introduction, message, forceToSet: true);
		return new() { Introduction = message };
	}
}
