using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Payroll.RunPayroll;
using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[RemoteService(false)]
public class LeaveRequestActionWorkflow(
	IEmployeeLeaveRepository employeeLeaveRepository,
	EmployeeLeaveManager employeeLeaveManager,
	ILeavePolicyRepository leavePolicyRepository,
	LeaveValidationService leaveValidationService,
	LeaveActorAccessService leaveActorAccessService,
	LeaveWorkCalendarUnitService leaveWorkCalendarUnitService,
	IPayrollInputRevisionStore payrollFence,
	PayrollSnapshotReviewInvalidator payrollSnapshotReviewInvalidator)
	: ApplicationService
{
	public async Task<LeaveActionResultDto> ApproveAsync(Guid leaveRequestId)
	{
		var leave = await GetForActionAsync(leaveRequestId);
		var leavePolicy = await leavePolicyRepository.GetWithRulesAsync(leave.LeavePolicyId)
			?? throw new EntityNotFoundException(typeof(LeavePolicy), leave.LeavePolicyId);
		var leaveRule = leavePolicy.Rules.FirstOrDefault(x => x.Id == leave.LeavePolicyRuleId)
			?? throw new BusinessException(HRErrorCodes.LeavePolicyRuleNotFound);

		EnsureNotTerminalForApproverAction(leave.Status);
		if (!IsValidStatusTransition(leave.Status, EmployeeLeaveStatusType.Approved))
		{
			throw new BusinessException(HRErrorCodes.LeaveCannotActOnLeaveState);
		}

		var actorContext = await leaveActorAccessService.ResolveContextAsync();
		if (!actorContext.IsAdminBypass)
		{
			await leaveValidationService.EnsureActorMayChangeLeaveStatusAsync(
				leave.EmployeeId,
				actorContext.ActorEmployeeId!.Value);
		}

		var approvedLeaveUnits = await leaveWorkCalendarUnitService.CalculateUnitsAsync(
			leave.EmployeeId,
			leave.StartDate.DateTime,
			leave.EndDate.DateTime,
			leave.HalfDay,
			leavePolicy.AcademicYearId);
		await leaveValidationService.EnsureSufficientLeaveBalanceAsync(
			leave.EmployeeId,
			leavePolicy,
			leaveRule,
			approvedLeaveUnits,
			leave.StartDate.DateTime);

		await employeeLeaveManager.ApproveAsync(
			leave,
			leaveRule.PaidType,
			approvedLeaveUnits);
		await payrollSnapshotReviewInvalidator.InvalidateUnlockedForEmployeesAsync(new[] { leave.EmployeeId });

		return new LeaveActionResultDto
		{
			Id = leave.Id,
			Status = EmployeeLeaveStatusType.Approved.ToString().ToUpperInvariant(),
			Message = "Leave request approved successfully"
		};
	}

	public async Task<LeaveActionResultDto> RejectAsync(Guid leaveRequestId, LeaveRejectionRequestDto input)
	{
		var leave = await GetForActionAsync(leaveRequestId);

		EnsureNotTerminalForApproverAction(leave.Status);
		if (!IsValidStatusTransition(leave.Status, EmployeeLeaveStatusType.Rejected))
		{
			throw new BusinessException(HRErrorCodes.LeaveCannotActOnLeaveState);
		}

		var actorContext = await leaveActorAccessService.ResolveContextAsync();
		if (!actorContext.IsAdminBypass)
		{
			await leaveValidationService.EnsureActorMayChangeLeaveStatusAsync(
				leave.EmployeeId,
				actorContext.ActorEmployeeId!.Value);
		}

		await employeeLeaveManager.UpdateLeaveRequestStatusAsync(
			leave,
			EmployeeLeaveStatusType.Rejected,
			rejectionReason: input.Remarks);
		await payrollSnapshotReviewInvalidator.InvalidateUnlockedForEmployeesAsync(new[] { leave.EmployeeId });

		return new LeaveActionResultDto
		{
			Id = leave.Id,
			Status = EmployeeLeaveStatusType.Rejected.ToString().ToUpperInvariant(),
			Message = "Leave request rejected successfully"
		};
	}

	public async Task<LeaveRequestDeleteDto> DeleteAsync(Guid leaveRequestId)
	{
		var leave = await GetForActionAsync(leaveRequestId);

		if (leave.Status == EmployeeLeaveStatusType.Cancelled)
		{
			throw new BusinessException(HRErrorCodes.LeaveAlreadyCancelled);
		}

		var actorContext = await leaveActorAccessService.ResolveContextAsync();
		var isApprovedLeaveCancellation = leave.Status == EmployeeLeaveStatusType.Approved;
		if (isApprovedLeaveCancellation)
		{
			if (!actorContext.IsAdminBypass)
			{
				await leaveValidationService.EnsureActorMayChangeLeaveStatusAsync(
					leave.EmployeeId,
					actorContext.ActorEmployeeId!.Value);
			}
		}
		else if (!actorContext.IsAdminBypass && leave.EmployeeId != actorContext.ActorEmployeeId!.Value)
		{
			throw new BusinessException(HRErrorCodes.LeaveDeleteOwnOnly);
		}

		await employeeLeaveManager.CancelAsync(leave, allowApproved: isApprovedLeaveCancellation);
		await payrollSnapshotReviewInvalidator.InvalidateUnlockedForEmployeesAsync(new[] { leave.EmployeeId });

		return new LeaveRequestDeleteDto { Id = leave.Id };
	}

	public async Task<LeaveRequestDeleteDto> DeleteMyAsync(Guid leaveRequestId)
	{
		var actorEmployeeId = await leaveActorAccessService.ResolveCurrentActorEmployeeIdStrictAsync();

		var leave = await GetForActionAsync(leaveRequestId);

		LeaveActorAccessService.EnsureLeaveBelongsToActor(leave.EmployeeId, actorEmployeeId);

		if (leave.Status == EmployeeLeaveStatusType.Cancelled)
		{
			throw new BusinessException(HRErrorCodes.LeaveAlreadyCancelled);
		}

		await employeeLeaveManager.CancelAsync(leave);
		await payrollSnapshotReviewInvalidator.InvalidateUnlockedForEmployeesAsync(new[] { leave.EmployeeId });
		return new LeaveRequestDeleteDto { Id = leave.Id };
	}

	private async Task<EmployeeLeave> GetForActionAsync(Guid leaveRequestId)
	{
		// Two different requests can draw from the same balance. Locking just one leave row
		// would still let both approvals validate against the same available days.
		await payrollFence.LockAsync();
		return await employeeLeaveRepository.FindWithoutDetailsAsync(leaveRequestId)
			?? throw new EntityNotFoundException(typeof(EmployeeLeave), leaveRequestId);
	}

	private static void EnsureNotTerminalForApproverAction(EmployeeLeaveStatusType status)
	{
		if (status is EmployeeLeaveStatusType.Approved
		    or EmployeeLeaveStatusType.Rejected
		    or EmployeeLeaveStatusType.Cancelled)
		{
			throw new BusinessException(HRErrorCodes.LeaveConflictTerminalState);
		}
	}

	private static bool IsValidStatusTransition(EmployeeLeaveStatusType from, EmployeeLeaveStatusType to)
	{
		return (from, to) switch
		{
			(EmployeeLeaveStatusType.Pending, EmployeeLeaveStatusType.Reviewed) => true,
			(EmployeeLeaveStatusType.Pending, EmployeeLeaveStatusType.Approved) => true,
			(EmployeeLeaveStatusType.Pending, EmployeeLeaveStatusType.Rejected) => true,
			(EmployeeLeaveStatusType.Pending, EmployeeLeaveStatusType.Cancelled) => true,
			(EmployeeLeaveStatusType.Reviewed, EmployeeLeaveStatusType.Approved) => true,
			(EmployeeLeaveStatusType.Reviewed, EmployeeLeaveStatusType.Rejected) => true,
			(EmployeeLeaveStatusType.Reviewed, EmployeeLeaveStatusType.Cancelled) => true,
			_ => false
		};
	}
}
