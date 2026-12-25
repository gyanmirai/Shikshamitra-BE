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

public partial class LeaveRequestActionWorkflow
{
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

		await availability.EnsureAvailableUnderFenceAsync();
		await leaveValidationService.EnsureCancellationAllowedAsync(leave);
		if (isApprovedLeaveCancellation)
			await payrollWriteGuard.EnsureLeaveEditableUnderFenceAsync(leave.EmployeeId, leave.StartDateOnly, leave.EndDateOnly);
		await employeeLeaveManager.CancelAsync(leave, allowApproved: isApprovedLeaveCancellation);
		if (isApprovedLeaveCancellation) await payrollSnapshotReviewInvalidator.InvalidateLeaveAsync(leave);
		await notifications.LeaveDecidedAsync(leave);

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

		await availability.EnsureAvailableUnderFenceAsync();
		await leaveValidationService.EnsureCancellationAllowedAsync(leave);
		await employeeLeaveManager.CancelAsync(leave);
		return new LeaveRequestDeleteDto { Id = leave.Id };
	}
}
