using System;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Employees.PersonalInfo;

public class EmployeeRehireCoordinator(
	IEmployeeRepository employees, IEmployeeAuthorizationService access, ICurrentTenant tenant,
	ICurrentUser actor, IClock clock, EmployeeLifecycleLock lifecycleLock,
	IdentityUserManager users, IUnitOfWorkManager units, IEmployeeCacheManager cache) : ITransientDependency
{
	public async Task ReserveAsync(Guid previousId, CreateEmployeePersonalInfoDto input)
	{
		if (tenant.Id is not Guid school || actor.Id == null || units.Current?.Options.IsTransactional != true)
			throw new AbpAuthorizationException();

		// Serialize the predecessor check, identity handover and replacement with other school writes.
		var login = await lifecycleLock.AcquireAsync(previousId);
		await access.CheckEmployeeScopedPermissionAsync(previousId, ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View);
		await access.CheckEmployeeModifyAccessAsync(previousId);
		var previous = await employees.GetAsync(previousId);
		EmployeeLifecycleLock.CheckLink(previous, login);
		if (previous.TenantId != school || previous.UserId == actor.Id)
			throw new AbpAuthorizationException();
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.Now.ToUniversalTime(),
			TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")));
		previous.ReserveRehire(input.DateOfJoining, today, input.PanNo, input.AdharNo, input.DateOfBirth);
		await employees.UpdateAsync(previous, autoSave: true);
		units.Current.OnCompleted(() => cache.InvalidateEmployeeAsync(previousId));

		if (previous.UserId is not Guid id) return;
		var user = await users.FindByIdAsync(id.ToString());
		if (user == null || user.IsActive || user.TenantId != school ||
			await employees.AnyAsync(x => x.UserId == id && x.Id != previousId))
			throw new BusinessException(HRErrorCodes.EmployeeAccountLinkInvalid);

		// Keep the original contact on the employment record. Release only the disabled login's address.
		if (input.Email is { } address && string.Equals(address.Trim(), user.Email, StringComparison.OrdinalIgnoreCase) &&
			!(await users.SetEmailAsync(user, EmployeeAccountEmailUserValidator.RetiredAddress(id))).Succeeded)
			throw new BusinessException(HRErrorCodes.EmployeeAccountLinkInvalid);
	}
}
