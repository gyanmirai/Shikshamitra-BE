using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

/// <summary>Shortens approved leave. Callers authorize the change and hold the payroll and shift fences.</summary>
public partial class LeaveEarlyReturnService(
	IRepository<EmployeeLeaveEarlyReturn, Guid> earlyReturns,
	IEmployeeLeaveRepository leaves,
	ILeavePolicyRepository leavePolicies,
	EmployeeLeaveManager leaveManager,
	LeaveValidationService validation,
	LeaveWorkCalendarUnitService units,
	AttendancePayrollWriteGuard payrollGuard,
	PayrollSnapshotReviewInvalidator payrollReviews,
	EmploymentPersonReader people,
	HrNotificationCapture notifications,
	ICurrentUser currentUser) : ITransientDependency
{
	internal async Task<EmployeeLeaveEarlyReturn> EndUnderFenceAsync(EmployeeLeave leave, DateOnly returnDate, string reason)
	{
		if (leave.Status != EmployeeLeaveStatusType.Approved)
			throw new BusinessException(HRErrorCodes.LeaveCannotActOnLeaveState);
		if (returnDate <= leave.StartDateOnly || returnDate > leave.EndDateOnly)
			throw new BusinessException(HRErrorCodes.LeaveEarlyReturnDateInvalid)
				.WithData("startDate", leave.StartDateOnly).WithData("endDate", leave.EndDateOnly);
		await validation.EnsureCancellationAllowedAsync(leave);
		return await ShortenApprovedAsync(leave, returnDate, reason);
	}

	/// <param name="returnDate">First day no longer on leave. The leave's first day releases every day of it.</param>
	private async Task<EmployeeLeaveEarlyReturn> ShortenApprovedAsync(EmployeeLeave leave, DateOnly returnDate, string reason,
		bool recordedByExit = false)
	{
		var previousEnd = leave.EndDateOnly;
		var lockedUntil = await payrollGuard.FindLastLockedLeaveDayUnderFenceAsync(leave.EmployeeId, returnDate, previousEnd);
		var lastDay = lockedUntil ?? returnDate.AddDays(-1);

		// The leave cannot cost more than was approved, even if the work calendar changed since.
		var keptUnits = Math.Min(leave.ApprovedLeaveUnits, await CountUnitsAsync(leave, leave.StartDateOnly, lastDay));
		var creditUnits = lockedUntil is null ? 0m : Math.Min(keptUnits, await CountUnitsAsync(leave, returnDate, lastDay));
		if (lastDay == previousEnd && creditUnits == 0m)
			throw new BusinessException(HRErrorCodes.LeaveEarlyReturnNothingToRestore);

		var record = leaveManager.EndEarly(leave, returnDate, lastDay, reason, keptUnits, creditUnits, UserId(), recordedByExit);
		await leaves.UpdateAsync(leave);
		await earlyReturns.InsertAsync(record);
		await payrollReviews.InvalidateLeaveDaysAsync(leave.EmployeeId, leave.StartDateOnly, previousEnd);
		await notifications.LeaveCreditChangedAsync(record);
		return record;
	}

	private async Task<decimal> CountUnitsAsync(EmployeeLeave leave, DateOnly from, DateOnly to)
	{
		var policy = await leavePolicies.FindWithoutDetailsAsync(leave.LeavePolicyId)
			?? throw new EntityNotFoundException(typeof(LeavePolicy), leave.LeavePolicyId);
		return await units.CalculateUnitsAsync(leave.EmployeeId, from.ToDateTime(TimeOnly.MinValue),
			to.ToDateTime(TimeOnly.MinValue), halfDay: false, policy.AcademicYearId);
	}

	internal async Task<EmployeeLeaveEarlyReturn> DecideCreditUnderFenceAsync(EmployeeLeave leave, bool approve, string? remarks)
	{
		var record = await earlyReturns.FirstOrDefaultAsync(x =>
				x.EmployeeLeaveId == leave.Id && x.CreditStatus == LeaveCreditStatus.Pending)
			?? throw new BusinessException(HRErrorCodes.LeaveCreditNotPending);
		if (approve)
		{
			if (await people.IsSamePersonAsync(record.RecordedBy, UserId()))
				throw new BusinessException(HRErrorCodes.LeaveCreditSecondPersonRequired);
			await validation.EnsureCancellationAllowedAsync(leave);
		}
		leaveManager.DecideCredit(leave, record, approve, UserId(), remarks);
		await leaves.UpdateAsync(leave);
		await earlyReturns.UpdateAsync(record);
		await notifications.LeaveCreditChangedAsync(record);
		return record;
	}

	private Guid UserId() => currentUser.Id ?? throw new AbpAuthorizationException();
}
