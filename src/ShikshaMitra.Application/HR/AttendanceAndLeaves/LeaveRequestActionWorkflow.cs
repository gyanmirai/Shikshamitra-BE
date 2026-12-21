using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.WorkShifts;
using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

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
	IEmployeeShiftWriteFence shiftFence,
	PayrollSnapshotReviewInvalidator payrollSnapshotReviewInvalidator,
	LeaveShiftCoverageService shiftCoverage)
	: ApplicationService
{
	public async Task<LeaveActionResultDto> ApproveAsync(Guid leaveRequestId, LeaveApprovalRequestDto? input = null)
	{
		var leave = await GetForMarkedAwareActionAsync(leaveRequestId);
		if (leave.HasShiftRelativeEvidence)
			await leaveActorAccessService.EnsureMarkedApproverAsync(leave.EmployeeId);

		var leavePolicy = await leavePolicyRepository.GetWithRulesAsync(leave.LeavePolicyId)
			?? throw new EntityNotFoundException(typeof(LeavePolicy), leave.LeavePolicyId);
		var leaveRule = leavePolicy.Rules.FirstOrDefault(x => x.Id == leave.LeavePolicyRuleId)
			?? throw new BusinessException(HRErrorCodes.LeavePolicyRuleNotFound);

		EnsureNotTerminalForApproverAction(leave.Status);
		if (!IsValidStatusTransition(leave.Status, EmployeeLeaveStatusType.Approved))
		{
			throw new BusinessException(HRErrorCodes.LeaveCannotActOnLeaveState);
		}

		HalfDayLeaveWindowResolver.Window? approvedWindow = null;
		if (leave.HasShiftRelativeEvidence)
		{
			await shiftCoverage.EnsureEnabledAsync();
			var half = leave.ShiftHalf ?? throw new BusinessException(HRErrorCodes.LeaveHalfDayConfirmationRequired);
			LeaveShiftCoverageService.EnsureConfirmationFields(input, input?.ConfirmedDate);
			approvedWindow = await shiftCoverage.ResolveAsync(leave.EmployeeId, leave.StartDateOnly, half);
			LeaveShiftCoverageService.Confirm(approvedWindow, input!, input?.ConfirmedDate);
		}
		else
			await EnsureLegacyApproverAsync(leave.EmployeeId);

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
			approvedLeaveUnits,
			approvedWindow);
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
		var leave = await GetForMarkedAwareActionAsync(leaveRequestId);
		if (leave.HasShiftRelativeEvidence)
			await leaveActorAccessService.EnsureMarkedApproverAsync(leave.EmployeeId);

		EnsureNotTerminalForApproverAction(leave.Status);
		if (!IsValidStatusTransition(leave.Status, EmployeeLeaveStatusType.Rejected))
		{
			throw new BusinessException(HRErrorCodes.LeaveCannotActOnLeaveState);
		}

		if (!leave.HasShiftRelativeEvidence)
			await EnsureLegacyApproverAsync(leave.EmployeeId);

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
		var leave = await GetForMarkedAwareActionAsync(leaveRequestId);
		if (leave.HasShiftRelativeEvidence)
			await leaveActorAccessService.EnsureMarkedApproverAsync(leave.EmployeeId);

		if (leave.Status == EmployeeLeaveStatusType.Cancelled)
		{
			throw new BusinessException(HRErrorCodes.LeaveAlreadyCancelled);
		}

		var isApprovedLeaveCancellation = leave.Status == EmployeeLeaveStatusType.Approved;
		if (!leave.HasShiftRelativeEvidence)
		{
			if (isApprovedLeaveCancellation)
				await EnsureLegacyApproverAsync(leave.EmployeeId);
			else
			{
				var actorContext = await leaveActorAccessService.ResolveContextAsync();
				if (!actorContext.IsAdminBypass && leave.EmployeeId != actorContext.ActorEmployeeId)
					throw new BusinessException(HRErrorCodes.LeaveDeleteOwnOnly);
			}
		}

		await employeeLeaveManager.CancelAsync(leave, allowApproved: isApprovedLeaveCancellation);
		await payrollSnapshotReviewInvalidator.InvalidateUnlockedForEmployeesAsync(new[] { leave.EmployeeId });

		return new LeaveRequestDeleteDto { Id = leave.Id };
	}

	public async Task<LeaveRequestDeleteDto> DeleteMyAsync(Guid leaveRequestId)
	{
		var leave = await GetForMarkedAwareActionAsync(leaveRequestId);
		await leaveActorAccessService.EnsureCanReadLeaveAsync(new LeaveReadTarget
		{
			Id = leave.Id, EmployeeId = leave.EmployeeId, IsMarked = leave.HasShiftRelativeEvidence
		}, selfService: true);

		if (leave.Status == EmployeeLeaveStatusType.Cancelled)
		{
			throw new BusinessException(HRErrorCodes.LeaveAlreadyCancelled);
		}

		await employeeLeaveManager.CancelAsync(leave);
		await payrollSnapshotReviewInvalidator.InvalidateUnlockedForEmployeesAsync(new[] { leave.EmployeeId });
		return new LeaveRequestDeleteDto { Id = leave.Id };
	}

	private async Task<EmployeeLeave> GetForMarkedAwareActionAsync(Guid leaveRequestId)
	{
		await payrollFence.LockAsync();
		var target = await employeeLeaveRepository.FindReadTargetAsync(leaveRequestId)
			?? throw new EntityNotFoundException(typeof(EmployeeLeave), leaveRequestId);
		if (target.IsMarked)
			await shiftFence.LockAsync(target.EmployeeId);

		return await employeeLeaveRepository.FindWithoutDetailsAsync(leaveRequestId)
			?? throw new EntityNotFoundException(typeof(EmployeeLeave), leaveRequestId);
	}

	private async Task EnsureLegacyApproverAsync(Guid employeeId)
	{
		var actor = await leaveActorAccessService.ResolveContextAsync();
		if (!actor.IsAdminBypass)
			await leaveValidationService.EnsureActorMayChangeLeaveStatusAsync(employeeId, actor.ActorEmployeeId!.Value);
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
