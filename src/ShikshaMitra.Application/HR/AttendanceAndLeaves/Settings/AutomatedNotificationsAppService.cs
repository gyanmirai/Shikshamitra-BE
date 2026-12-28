using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Notification;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

[RemoteService(false)]
[Authorize(Permission.View)]
public class AutomatedNotificationsAppService(IAutomatedNotificationsRepository repository, HrNotificationAccess access,
	IPayrollInputRevisionStore revisions) :
	CrudAppService<AutomatedNotificationsSettings, AutomatedNotificationsSettingsDto, Guid,
		PagedAndSortedResultRequestDto, AutomatedNotificationsSettingsDto>(repository),
	IAutomatedNotificationsAppService
{
	public override async Task<PagedResultDto<AutomatedNotificationsSettingsDto>> GetListAsync(PagedAndSortedResultRequestDto input)
	{
		await access.RequireSchoolAsync();
		input.Sorting = nameof(AutomatedNotificationsSettings.EmployeeAttendanceStatusType);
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
		var school = await access.RequireSchoolAsync();
		await revisions.LockAsync();
		var existing = await repository.FindAsync(x => x.TenantId == school &&
			x.EmployeeAttendanceStatusType == input.EmployeeAttendanceStatusType);
		if (existing != null) return await MapToGetOutputDtoAsync(existing);
		input.Id = Guid.Empty;
		return await base.CreateAsync(input);
	}

	[Authorize(Permission.Add)]
	public override async Task<AutomatedNotificationsSettingsDto> UpdateAsync(Guid id, AutomatedNotificationsSettingsDto input)
	{
		var school = await access.RequireSchoolAsync();
		await revisions.LockAsync();
		var existing = await repository.GetAsync(x => x.TenantId == school && x.Id == id);
		if (existing.EmployeeAttendanceStatusType != input.EmployeeAttendanceStatusType)
			throw new AbpValidationException("Disable the original attendance status before changing it.");
		input.Id = id;
		return await base.UpdateAsync(id, input);
	}

	[Authorize(Permission.Delete)]
	public override async Task DeleteAsync(Guid id)
	{
		await access.RequireSchoolAsync();
		await revisions.LockAsync();
		await base.DeleteAsync(id);
	}
}
