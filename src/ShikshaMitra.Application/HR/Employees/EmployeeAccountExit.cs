using Microsoft.Extensions.Logging;
using Volo.Abp.Uow;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Employees;

public class EmployeeAccountExit(IEmployeeRepository employees, IdentityUserManager users, ICurrentTenant tenant,
	ICurrentUser actor, EmployeeCredentialRevoker credentials,
	IUserScopeAssignmentRepository assignments, HrUserScopeAccessService scopes,
	IUnitOfWorkManager units, IEmployeeEmailService mailer, ILogger<EmployeeAccountExit> logger) : ITransientDependency
{
	public async Task ApproveRehireAsync(Employee employee)
	{
		if (!employee.AwaitingRehireApproval) return;
		var user = await FindDisabledUserAsync(employee);
		employee.ApproveRehire();
		await employees.UpdateAsync(employee, autoSave: true);
		await EnableAsync(user);
		await mailer.ScheduleWelcomeAsync(units.Current, tenant, logger, employee.Id, user.Email, employee.EmployeeName,
			new EmployeeAccountSetup(user.Id, tenant.Id, user.UserName, await users.GeneratePasswordResetTokenAsync(user)));
	}

	/// <summary>Turns the login back on after an undone exit. Access scopes removed at the exit are assigned again separately.</summary>
	public async Task RestoreSignInAsync(Employee employee)
	{
		if (employee.EmployeeStatusType != EmployeeStatusType.Active || employee.AwaitingRehireApproval)
			throw new BusinessException(HRErrorCodes.EmployeeAccountLinkInvalid);
		await EnableAsync(await FindDisabledUserAsync(employee));
	}

	public async Task<bool> IsSignInOffAsync(Employee employee) =>
		employee.EmployeeStatusType == EmployeeStatusType.Active && employee.UserId is { } id &&
		await users.FindByIdAsync(id.ToString()) is { IsActive: false };

	private async Task<IdentityUser> FindDisabledUserAsync(Employee employee)
	{
		if (employee.UserId is not { } id || actor.Id == null || actor.Id == id ||
			tenant.Id == null || tenant.Id != employee.TenantId)
			throw new AbpAuthorizationException();
		var user = await users.FindByIdAsync(id.ToString());
		if (user == null || user.IsActive || user.TenantId != tenant.Id || await scopes.IsAdminUserAsync(id) ||
			await employees.AnyAsync(x => x.UserId == id && x.Id != employee.Id))
			throw new BusinessException(HRErrorCodes.EmployeeAccountLinkInvalid);
		return user;
	}

	private async Task EnableAsync(IdentityUser user)
	{
		user.SetIsActive(true);
		if (!(await users.UpdateSecurityStampAsync(user)).Succeeded)
			throw new BusinessException(HRErrorCodes.EmployeeAccountLinkInvalid);
	}

	public async Task DisableAsync(Employee employee)
	{
		if (employee.UserId is not { } id) return;
		if (actor.Id == null || actor.Id == id || employee.TenantId != tenant.Id || tenant.Id == null)
			throw new AbpAuthorizationException();

		var user = await users.FindByIdAsync(id.ToString());
		if (user == null || user.TenantId != tenant.Id || await employees.AnyAsync(x => x.UserId == id && x.Id != employee.Id))
			throw new BusinessException(HRErrorCodes.EmployeeAccountLinkInvalid);

		if (await scopes.IsAdminUserAsync(id))
			throw new AbpAuthorizationException();

		user.SetIsActive(false);
		if (!(await users.UpdateSecurityStampAsync(user)).Succeeded)
			throw new BusinessException(HRErrorCodes.EmployeeAccountLinkInvalid);
		await credentials.RevokeAsync(id, HRErrorCodes.EmployeeAccountLinkInvalid);

		var direct = await assignments.GetListAsync(x => x.UserId == id && x.IsActive);
		foreach (var scope in direct) scope.Deactivate();
		if (direct.Count != 0) await assignments.UpdateManyAsync(direct);
		await scopes.InvalidateUserScopeCacheAsync(id);
	}
}
