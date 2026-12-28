using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EventBus.Distributed;
using Volo.Abp.Identity;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees;

/// <summary>Changes or undoes a recorded exit after a second person with payroll lock permission approves it.</summary>
[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View)]
public class EmployeeExitCorrectionAppService(
	IRepository<EmployeeExitCorrection, Guid> corrections,
	IEmployeeRepository employees,
	IEmployeeAuthorizationService authorization,
	IStaffServiceBookWriteLock serviceBookLock,
	EmployeeLifecycleLock lifecycleLock,
	EmployeeExitRecorder exits,
	EmployeeExitImpactReader impact,
	EmployeeAccountExit accounts,
	EmploymentPersonReader people,
	IEmployeeCacheManager cache,
	IDistributedEventBus events,
	HrNotificationCapture notifications) : ApplicationService, IEmployeeExitCorrectionAppService
{
	private const int MaxListed = 20;

	public virtual async Task<EmployeeExitImpactDto> GetImpactAsync(Guid employeeId, DateOnly lastDay)
	{
		await authorization.CheckEmployeeModifyAccessAsync(employeeId);
		await employees.GetAsync(employeeId);
		return await impact.ReadAsync(employeeId, lastDay);
	}

	public virtual async Task<List<EmployeeExitCorrectionDto>> GetListAsync(Guid employeeId)
	{
		await authorization.CheckEmployeeScopedPermissionAsync(employeeId, ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View);
		var rows = await AsyncExecuter.ToListAsync((await corrections.GetQueryableAsync())
			.Where(x => x.EmployeeId == employeeId).OrderByDescending(x => x.CreationTime).Take(MaxListed));
		var result = rows.Select(ToDto).ToList();
		if (IsUndone(rows.FirstOrDefault()))
		{
			var employee = await employees.GetAsync(employeeId);
			result[0].SignInOff = employee.EmployeeStatusType == EmployeeStatusType.Active && await accounts.IsSignInOffAsync(employee);
		}
		return result;
	}

	[UnitOfWork(true)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	public virtual async Task<EmployeeExitCorrectionDto> RequestAsync(Guid employeeId, RequestEmployeeExitCorrectionDto input)
	{
		var employee = await LockEmployeeAsync(employeeId);
		await authorization.CheckEmployeeModifyAccessAsync(employeeId);
		await EnsureNotOwnRecordAsync(employee);
		if (await corrections.AnyAsync(x => x.EmployeeId == employeeId && x.Status == EmployeeExitCorrectionStatus.Pending))
			throw new BusinessException(HRErrorCodes.ExitCorrectionPending);

		DateOnly? lastDay = null;
		if (input.Type != EmployeeExitCorrectionType.UndoExit)
		{
			lastDay = input.LastDay ?? throw new BusinessException(HRErrorCodes.EmployeeStatusEffectiveDateRequired);
			EnsureLastDayAllowed(employee, lastDay.Value);
		}

		var correction = new EmployeeExitCorrection(GuidGenerator.Create(), employee, lastDay, input.Reason, UserId());
		await corrections.InsertAsync(correction, autoSave: true);
		await notifications.ExitCorrectionChangedAsync(correction);
		return ToDto(correction);
	}

	[UnitOfWork(true)]
	public virtual async Task<EmployeeExitCorrectionDto> DecideAsync(Guid employeeId, Guid id, DecideEmployeeExitCorrectionDto input)
	{
		var employee = await LockEmployeeAsync(employeeId);
		await authorization.CheckEmployeeScopedPermissionAsync(employeeId, ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View);
		var correction = await corrections.GetAsync(x => x.Id == id && x.EmployeeId == employeeId);
		// The requester may withdraw the request without payroll permission.
		var withdrawing = input.Approve != true && correction.RequestedBy == CurrentUser.Id;
		if (!withdrawing)
		{
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Lock);
			await EnsureNotOwnRecordAsync(employee);
		}

		if (input.Approve != true)
		{
			correction.Decline(UserId(), Clock.Now, input.Remarks);
			await corrections.UpdateAsync(correction, autoSave: true);
			await notifications.ExitCorrectionChangedAsync(correction);
			return ToDto(correction);
		}

		if (await people.IsSamePersonAsync(correction.RequestedBy, UserId()))
			throw new BusinessException(HRErrorCodes.ExitCorrectionSecondPersonRequired);
		if (correction.NewLastDay is { } lastDay) EnsureLastDayAllowed(employee, lastDay);
		var previousStatus = employee.EmployeeStatusType;
		correction.Approve(employee, UserId(), Clock.Now, input.Remarks);
		await corrections.UpdateAsync(correction);
		await employees.UpdateAsync(employee, autoSave: true);
		await exits.RecordCorrectionAsync(employee, correction);
		CurrentUnitOfWork!.OnCompleted(() => cache.InvalidateEmployeeAsync(employeeId));
		await events.PublishAsync(new HR.Events.EmployeeStatusChangedEto
		{
			EmployeeId = employeeId,
			PreviousStatus = previousStatus?.ToString(),
			CurrentStatus = employee.EmployeeStatusType?.ToString() ?? string.Empty,
			ChangeReason = correction.Reason,
			EffectiveDate = employee.StatusEffectiveDate,
			TenantId = CurrentTenant.Id,
			ChangedAt = Clock.Now
		});
		await notifications.ExitCorrectionChangedAsync(correction);
		return ToDto(correction);
	}

	[UnitOfWork(true)]
	[Authorize(IdentityPermissions.Users.Update)]
	public virtual async Task RestoreSignInAsync(Guid employeeId)
	{
		var employee = await LockEmployeeAsync(employeeId);
		await authorization.CheckEmployeeModifyAccessAsync(employeeId);
		var latest = await AsyncExecuter.FirstOrDefaultAsync((await corrections.GetQueryableAsync())
			.Where(x => x.EmployeeId == employeeId).OrderByDescending(x => x.CreationTime));
		// Someone who was still waiting for activation gets sign-in through activation instead.
		if (!IsUndone(latest) || employee.EmployeeStatusType != EmployeeStatusType.Active) throw new BusinessException(HRErrorCodes.ExitCorrectionOutdated);
		await accounts.RestoreSignInAsync(employee);
	}

	private static bool IsUndone(EmployeeExitCorrection? correction) => correction is
	{ Type: EmployeeExitCorrectionType.UndoExit, Status: EmployeeExitCorrectionStatus.Approved };

	private async Task<Employee> LockEmployeeAsync(Guid employeeId)
	{
		if (CurrentTenant.Id is not Guid school || CurrentUser.TenantId != school) throw new AbpAuthorizationException();
		// Same order as an exit: service book, login scope, then the school payroll revision.
		await serviceBookLock.AcquireAsync(school, employeeId);
		var login = await lifecycleLock.AcquireAsync(employeeId);
		var employee = await employees.GetAsync(employeeId);
		EmployeeLifecycleLock.CheckLink(employee, login);
		return employee;
	}

	private void EnsureLastDayAllowed(Employee employee, DateOnly lastDay)
	{
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(Clock.Now.ToUniversalTime(),
			TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")));
		if (lastDay > today) throw new BusinessException(HRErrorCodes.EmployeeStatusFutureEffectiveDate);
		if (lastDay < EmployeeLifecycleEligibility.GetEffectiveEmploymentStartDate(employee))
			throw new BusinessException(HRErrorCodes.EmployeeStatusEffectiveDateBeforeJoining);
	}

	private async Task EnsureNotOwnRecordAsync(Employee employee)
	{
		if (await people.IsOwnRecordAsync(employee.Id, UserId())) throw new BusinessException(HRErrorCodes.ExitCorrectionOwnRecord);
	}

	private Guid UserId() => CurrentUser.Id ?? throw new AbpAuthorizationException();

	private EmployeeExitCorrectionDto ToDto(EmployeeExitCorrection row) => new()
	{
		Id = row.Id,
		Type = row.Type,
		Status = row.Status,
		PreviousLastDay = row.PreviousLastDay,
		NewLastDay = row.NewLastDay,
		Reason = row.Reason,
		RequestedAt = row.CreationTime,
		RequestedByMe = row.RequestedBy == CurrentUser.Id,
		DecidedAt = row.DecidedAt,
		DecisionRemarks = row.DecisionRemarks
	};
}
