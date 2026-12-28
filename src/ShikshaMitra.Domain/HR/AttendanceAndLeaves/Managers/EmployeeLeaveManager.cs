using System;
using System.Threading.Tasks;
using ShikshaMitra.HR;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using Volo.Abp;
using Volo.Abp.Domain.Services;
using Volo.Abp.Guids;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class EmployeeLeaveManager(IEmployeeLeaveRepository employeeLeaveRepository, IGuidGenerator guidGenerator)
	: DomainService
{
	public EmployeeLeave IsLeaveStatusIsPending(EmployeeLeave employeeLeave)
	{
		if (employeeLeave.Status != EmployeeLeaveStatusType.Pending)
		{
			throw new BusinessException(HRErrorCodes.LeaveInvalidStatusTransition);
		}

		return employeeLeave;
	}

	public Task<EmployeeLeave> CreateAsync(
		Guid employeeId,
		Guid leavePolicyId,
		Guid leavePolicyRuleId,
		LeavePaidType paidType,
		DateTimeOffset startDate,
		DateTimeOffset endDate,
		string description,
		bool halfDay = false,
		bool autoApprove = false,
		decimal approvedLeaveUnits = 0m,
		LeaveHalfDaySession? halfDaySession = null,
		LeaveShiftHalf? shiftHalf = null,
		HalfDayLeaveWindowResolver.Window? approvedWindow = null)
	{
		var leaveId = guidGenerator.Create();
		var tenantId = CurrentTenant.Id;

		var leave = EmployeeLeave.Create(
			leaveId,
			tenantId,
			employeeId,
			leavePolicyId,
			leavePolicyRuleId,
			paidType,
			startDate,
			endDate,
			description,
			halfDay,
			halfDaySession,
			shiftHalf);

		if (autoApprove)
		{
			leave.RecordApproval(paidType, approvedLeaveUnits, approvedWindow);
		}

		return Task.FromResult(leave);
	}

	public async Task<EmployeeLeave> UpdateLeaveRequestStatusAsync(EmployeeLeave employeeLeave,
		EmployeeLeaveStatusType status, string? rejectionReason)
	{
		employeeLeave.UpdateLeaveStatus(status, rejectionReason);
		return await employeeLeaveRepository.UpdateAsync(employeeLeave);
	}

	public async Task<EmployeeLeave> ApproveAsync(
		EmployeeLeave employeeLeave,
		LeavePaidType paidType,
		decimal approvedLeaveUnits,
		HalfDayLeaveWindowResolver.Window? approvedWindow = null, string? remarks = null)
	{
		employeeLeave.RecordApproval(paidType, approvedLeaveUnits, approvedWindow, remarks);
		return await employeeLeaveRepository.UpdateAsync(employeeLeave);
	}

	/// <summary>Records the early return and shortens the leave to <paramref name="lastDay"/>.</summary>
	public EmployeeLeaveEarlyReturn EndEarly(
		EmployeeLeave leave, DateOnly returnDate, DateOnly lastDay, string reason,
		decimal keptUnits, decimal creditUnits, Guid recordedBy, bool recordedByExit = false)
	{
		var record = new EmployeeLeaveEarlyReturn(guidGenerator.Create(), CurrentTenant.Id, leave, returnDate, reason,
			leave.ApprovedLeaveUnits - keptUnits, creditUnits, recordedBy, recordedByExit);
		leave.EndEarly(lastDay, keptUnits, creditUnits);
		return record;
	}

	public void ShortenRequest(EmployeeLeave leave, DateOnly lastDay) => leave.ShortenRequest(lastDay);

	public void DecideCredit(EmployeeLeave leave, EmployeeLeaveEarlyReturn record, bool approve, Guid decidedBy, string? remarks)
	{
		record.DecideCredit(approve, decidedBy, Clock.Now, remarks);
		leave.DecideCredit(approve);
	}

	public void ReverseCredit(EmployeeLeave leave, EmployeeLeaveEarlyReturn record)
	{
		record.ReverseCredit();
		leave.ReverseCredit();
	}

	public async Task<EmployeeLeave> CancelAsync(EmployeeLeave employeeLeave, bool allowApproved = false)
	{
		employeeLeave.Cancel(allowApproved);
		return await employeeLeaveRepository.UpdateAsync(employeeLeave);
	}
}
