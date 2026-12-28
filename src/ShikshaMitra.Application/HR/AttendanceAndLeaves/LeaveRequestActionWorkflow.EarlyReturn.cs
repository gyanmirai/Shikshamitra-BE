using System;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveRequestActionWorkflow
{
	public async Task<LeaveEarlyReturnDto> EndEarlyAsync(Guid leaveRequestId, LeaveEndEarlyRequestDto input)
	{
		var leave = await GetForApproverActionAsync(leaveRequestId);
		var record = await earlyReturns.EndUnderFenceAsync(leave, input.ReturnDate, input.Reason);
		return LeaveManagementProjection.ToEarlyReturnDto(record, CurrentUser.Id);
	}

	public async Task<LeaveEarlyReturnDto> DecideCreditAsync(Guid leaveRequestId, bool approve, LeaveCreditDecisionRequestDto? input)
	{
		var leave = await GetForApproverActionAsync(leaveRequestId);
		var record = await earlyReturns.DecideCreditUnderFenceAsync(leave, approve, input?.Remarks);
		return LeaveManagementProjection.ToEarlyReturnDto(record, CurrentUser.Id);
	}

	private async Task<EmployeeLeave> GetForApproverActionAsync(Guid leaveRequestId)
	{
		var leave = await GetForMarkedAwareActionAsync(leaveRequestId);
		if (leave.HasShiftRelativeEvidence)
			await leaveActorAccessService.EnsureMarkedApproverAsync(leave.EmployeeId);
		else
			await EnsureLegacyApproverAsync(leave.EmployeeId);
		await availability.EnsureAvailableUnderFenceAsync();
		return leave;
	}
}
