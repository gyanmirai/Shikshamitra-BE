using ShikshaMitra.Common;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Notifications;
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
public partial class LeaveRequestActionWorkflow(
	IEmployeeLeaveRepository employeeLeaveRepository,
	EmployeeLeaveManager employeeLeaveManager,
	ILeavePolicyRepository leavePolicyRepository,
	LeaveValidationService leaveValidationService,
	LeaveActorAccessService leaveActorAccessService,
	LeaveWorkCalendarUnitService leaveWorkCalendarUnitService,
	IPayrollInputRevisionStore payrollFence,
	IEmployeeShiftWriteFence shiftFence,
	PayrollSnapshotReviewInvalidator payrollSnapshotReviewInvalidator,
	LeaveShiftCoverageService shiftCoverage,
	LeaveWorkedDayGuard workedDays,
	HrAvailabilityWriteGuard availability,
	AttendancePayrollWriteGuard payrollWriteGuard,
	LeaveEarlyReturnService earlyReturns,
	IHostTenantHrAvailabilityStore availabilityStore,
	HrNotificationCapture notifications)
	: ApplicationService
{
	public async Task<LeaveActionResultDto> ApproveAsync(Guid leaveRequestId, LeaveApprovalRequestDto? input = null)
	{
		var leave = await GetForMarkedAwareActionAsync(leaveRequestId);
		if (leave.HasShiftRelativeEvidence)
			await leaveActorAccessService.EnsureMarkedApproverAsync(leave.EmployeeId);
		else
			await EnsureLegacyApproverAsync(leave.EmployeeId);
		await availability.EnsureAvailableUnderFenceAsync();

		var leavePolicy = await leavePolicyRepository.GetWithRulesAsync(leave.LeavePolicyId)
			?? throw new EntityNotFoundException(typeof(LeavePolicy), leave.LeavePolicyId);
		var leaveRule = leavePolicy.Rules.FirstOrDefault(x => x.Id == leave.LeavePolicyRuleId)
			?? throw new BusinessException(HRErrorCodes.LeavePolicyRuleNotFound);

		EnsureNotTerminalForApproverAction(leave.Status);
		if (!IsValidStatusTransition(leave.Status, EmployeeLeaveStatusType.Approved))
		{
			throw new BusinessException(HRErrorCodes.LeaveCannotActOnLeaveState);
		}

		await payrollWriteGuard.EnsureLeaveEditableUnderFenceAsync(leave.EmployeeId, leave.StartDateOnly, leave.EndDateOnly);
		HalfDayLeaveWindowResolver.Window? approvedWindow = null;
		if (leave.HasShiftRelativeEvidence)
		{
			var half = leave.ShiftHalf ?? throw new BusinessException(HRErrorCodes.LeaveHalfDayConfirmationRequired);
			LeaveShiftCoverageService.EnsureConfirmationFields(input, input?.ConfirmedDate);
			approvedWindow = await shiftCoverage.ResolveAsync(leave.EmployeeId, leave.StartDateOnly, half);
			LeaveShiftCoverageService.Confirm(approvedWindow, input!, input?.ConfirmedDate);
		}

		await leaveValidationService.ValidateApprovalDatesAsync(leave);
		var start = leave.StartDateOnly.ToDateTime(TimeOnly.MinValue);
		var approvedLeaveUnits = await leaveWorkCalendarUnitService.CalculateUnitsAsync(
			leave.EmployeeId,
			start,
			leave.EndDateOnly.ToDateTime(TimeOnly.MinValue),
			leave.HalfDay,
			leavePolicy.AcademicYearId);
		await leaveValidationService.EnsureSufficientLeaveBalanceAsync(
			leave.EmployeeId,
			leavePolicy,
			leaveRule,
			approvedLeaveUnits,
			start);

		await workedDays.EnsureConfirmedAsync(leave.EmployeeId, leave.StartDateOnly, leave.EndDateOnly, leave.HalfDay,
			leaveRule.PaidType, leavePolicy.AcademicYearId, input?.ConfirmedWorkedDates);

		await employeeLeaveManager.ApproveAsync(
			leave,
			leaveRule.PaidType,
			approvedLeaveUnits,
			approvedWindow,
			input?.Remarks);
		await payrollSnapshotReviewInvalidator.InvalidateLeaveAsync(leave);
		await notifications.LeaveDecidedAsync(leave);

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
		else
			await EnsureLegacyApproverAsync(leave.EmployeeId);
		await availability.EnsureAvailableUnderFenceAsync();

		EnsureNotTerminalForApproverAction(leave.Status);
		if (!IsValidStatusTransition(leave.Status, EmployeeLeaveStatusType.Rejected))
		{
			throw new BusinessException(HRErrorCodes.LeaveCannotActOnLeaveState);
		}

		await employeeLeaveManager.UpdateLeaveRequestStatusAsync(
			leave,
			EmployeeLeaveStatusType.Rejected,
			rejectionReason: input.Remarks);
		await notifications.LeaveDecidedAsync(leave);

		return new LeaveActionResultDto
		{
			Id = leave.Id,
			Status = EmployeeLeaveStatusType.Rejected.ToString().ToUpperInvariant(),
			Message = "Leave request rejected successfully"
		};
	}

	private async Task<EmployeeLeave> GetForMarkedAwareActionAsync(Guid leaveRequestId)
	{
		await availabilityStore.EnsureSharedDatabaseAsync();
		await payrollFence.LockAsync();
		var target = await employeeLeaveRepository.FindReadTargetAsync(leaveRequestId)
			?? throw new EntityNotFoundException(typeof(EmployeeLeave), leaveRequestId);
		await shiftFence.LockAsync(target.EmployeeId);

		return await employeeLeaveRepository.FindWithoutDetailsAsync(leaveRequestId)
			?? throw new EntityNotFoundException(typeof(EmployeeLeave), leaveRequestId);
	}

	private async Task EnsureLegacyApproverAsync(Guid employeeId)
	{
		await leaveActorAccessService.EnsureIndependentApproverAsync(employeeId);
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
