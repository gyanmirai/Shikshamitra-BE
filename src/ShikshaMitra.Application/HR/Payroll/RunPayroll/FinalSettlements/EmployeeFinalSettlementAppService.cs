using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Prepares a leaver's dues for their last payroll. The school's normal payroll review and lock approve the amounts.</summary>
[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View)]
public class EmployeeFinalSettlementAppService(
	IRepository<EmployeeFinalSettlement, Guid> settlements,
	IRepository<PayrollRunItemSnapshot, Guid> snapshots,
	IEmployeeRepository employees,
	IEmployeeAuthorizationService authorization,
	EmploymentPersonReader people,
	IStaffServiceBookWriteLock serviceBookLock,
	EmployeeLifecycleLock lifecycleLock,
	IPayrollInputRevisionStore revisions,
	FinalSettlementEntitlementReader entitlements,
	PayrollDayPriceReader prices,
	FinalSettlementPoster poster) : ApplicationService, IEmployeeFinalSettlementAppService
{
	public virtual async Task<FinalSettlementDto> GetAsync(Guid employeeId)
	{
		await authorization.CheckEmployeeScopedPermissionAsync(employeeId, ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View);
		var employee = await employees.GetAsync(employeeId);
		return await ReadAsync(employee, RequireLastDay(employee));
	}

	[UnitOfWork(true)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public virtual async Task<FinalSettlementDto> SaveAsync(Guid employeeId, SaveFinalSettlementRequest input)
	{
		var (employee, lastDay) = await LockAsync(employeeId);
		var (settlement, _) = await poster.ReadAsync(employeeId);
		EnsureUnchanged(settlement, input.ConcurrencyStamp);

		var isNew = settlement == null;
		var payMonth = settlement?.PayMonth ?? await poster.FindPayMonthAsync(employeeId, lastDay)
			?? throw new BusinessException(HRErrorCodes.FinalSettlementNoOpenMonth);
		await revisions.LockMonthAsync(payMonth);
		settlement ??= new EmployeeFinalSettlement(GuidGenerator.Create(), CurrentTenant.Id, employeeId, lastDay, payMonth);

		var leave = await entitlements.ReadLeaveAsync(employee, lastDay, settlement.Id);
		if (input.LeaveDays > leave.Available)
			throw new BusinessException(HRErrorCodes.FinalSettlementLeaveDaysExceeded).WithData("available", leave.Available);
		// Salary tax has its own reviewed entry in payroll.
		if (input.Lines.Any(x => !x.IsEarning && SalaryTdsCalculator.IsIncomeTax(x.Name)))
			throw new BusinessException(HRErrorCodes.FinalSettlementIncomeTax);
		settlement.Update(ToTerms(input), leave.AcademicYearId, await prices.ReadAsync(employeeId, lastDay.Year, lastDay.Month));

		var (year, month, _) = PayrollRunRules.ParseMonth(payMonth);
		var payMonthStart = new DateOnly(year, month, 1);
		if (payMonthStart > lastDay && employee.FinalPayMonth != payMonthStart)
		{
			employee.SetFinalPayMonth(payMonthStart);
			await employees.UpdateAsync(employee, autoSave: true);
		}
		if (isNew) await settlements.InsertAsync(settlement, autoSave: true);
		else await settlements.UpdateAsync(settlement, autoSave: true);
		await poster.PostAsync(employee, settlement);
		await poster.RecordAsync(settlement, isNew ? "create" : "update",
			isNew ? "Added a final settlement to payroll." : "Changed a final settlement before its payroll was locked.");
		return await ReadAsync(employee, lastDay);
	}

	[UnitOfWork(true)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public virtual async Task<FinalSettlementDto> WithdrawAsync(Guid employeeId, string concurrencyStamp)
	{
		var (employee, lastDay) = await LockAsync(employeeId);
		var (settlement, _) = await poster.ReadAsync(employeeId);
		if (settlement == null) throw new BusinessException(HRErrorCodes.FinalSettlementChanged);
		EnsureUnchanged(settlement, concurrencyStamp);
		await revisions.LockMonthAsync(settlement.PayMonth);
		await poster.WithdrawAsync(employee, settlement, "Withdrawn by payroll.", refresh: true);
		return await ReadAsync(employee, lastDay);
	}

	private async Task<(Employee Employee, DateOnly LastDay)> LockAsync(Guid employeeId)
	{
		if (CurrentTenant.Id is not Guid school || CurrentUser.TenantId != school || CurrentUser.Id is not Guid actor)
			throw new AbpAuthorizationException();
		await authorization.CheckEmployeeScopedPermissionAsync(employeeId, ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments);
		// Same order as an exit correction: service book, login scope, then the school payroll revision.
		await serviceBookLock.AcquireAsync(school, employeeId);
		var login = await lifecycleLock.AcquireAsync(employeeId);
		var employee = await employees.GetAsync(employeeId);
		EmployeeLifecycleLock.CheckLink(employee, login);
		if (await people.IsOwnRecordAsync(employeeId, actor)) throw new BusinessException(HRErrorCodes.FinalSettlementOwnRecord);
		return (employee, RequireLastDay(employee));
	}

	private async Task<FinalSettlementDto> ReadAsync(Employee employee, DateOnly lastDay)
	{
		var (current, locked) = await poster.ReadAsync(employee.Id);
		var payMonth = current?.PayMonth ?? await poster.FindPayMonthAsync(employee.Id, lastDay);
		var leave = await entitlements.ReadLeaveAsync(employee, lastDay, current?.Id);
		var notice = await entitlements.ReadNoticeAsync(employee.Id, lastDay);
		var row = current == null ? null : await snapshots.FindAsync(x => x.EmployeeId == employee.Id && x.MonthYear == current.PayMonth);
		return new FinalSettlementDto
		{
			LastDay = lastDay,
			PayMonth = payMonth,
			PaidAfterExitMonth = payMonth != null && payMonth != FormattableString.Invariant($"{lastDay:yyyy-MM}"),
			DailyRate = (await prices.ReadAsync(employee.Id, lastDay.Year, lastDay.Month))?.DailyRate,
			LeaveDaysAvailable = leave.Available,
			SuggestedLeaveDays = leave.Encashable ? leave.Available : 0m,
			PendingLeaveDays = leave.Pending,
			LeaveYearClosed = leave.YearClosed,
			AgreedNoticeDays = notice.AgreedDays,
			NoticeGivenOn = notice.GivenOn,
			NoticeDaysShort = notice.DaysShort,
			Current = current == null ? null : ToDto(current),
			Payroll = row == null ? null : new FinalSettlementPayrollDto
			{
				NetPay = row.NetPay,
				BlockingIssues = (JsonSerializer.Deserialize<List<string>>(row.IssueCodesJson) ?? [])
					.Where(PayrollLockPreconditionGuard.IsBlockingLockIssue).ToList()
			},
			Locked = locked.Select(ToDto).ToList()
		};
	}

	private static DateOnly RequireLastDay(Employee employee) =>
		employee.EmployeeStatusType is EmployeeStatusType.Left or EmployeeStatusType.Retired && employee.StatusEffectiveDate is { } lastDay
			? lastDay : throw new BusinessException(HRErrorCodes.FinalSettlementRequiresExit);

	private static void EnsureUnchanged(EmployeeFinalSettlement? settlement, string? stamp)
	{
		if ((settlement?.ConcurrencyStamp ?? string.Empty) != (stamp ?? string.Empty))
			throw new BusinessException(HRErrorCodes.FinalSettlementChanged);
	}

	private static FinalSettlementTerms ToTerms(SaveFinalSettlementRequest input) =>
		new(input.LeaveDays, input.LeaveComponentId, input.Notice, input.NoticeDays, input.NoticeComponentId,
			input.Lines.Select(x => new FinalSettlementLine(x.Name, x.Amount, x.IsEarning, x.Reason, x.EarningComponentId)).ToList());

	private static FinalSettlementRecordDto ToDto(EmployeeFinalSettlement row) => new()
	{
		Id = row.Id,
		LastDay = row.LastDay,
		PayMonth = row.PayMonth,
		LeaveDays = row.LeaveDays,
		LeaveAmount = row.LeaveAmount,
		LeaveComponentId = row.LeaveComponentId,
		Notice = row.Notice,
		NoticeDays = row.NoticeDays,
		NoticeAmount = row.NoticeAmount,
		NoticeComponentId = row.NoticeComponentId,
		Lines = row.GetLines().Select(x => new FinalSettlementLineDto
		{ Name = x.Name, Amount = x.Amount, IsEarning = x.IsEarning, Reason = x.Reason, EarningComponentId = x.EarningComponentId }).ToList(),
		Total = row.GetPostings().Sum(x => x.IsEarning ? x.Amount : -x.Amount),
		ConcurrencyStamp = row.ConcurrencyStamp
	};
}
