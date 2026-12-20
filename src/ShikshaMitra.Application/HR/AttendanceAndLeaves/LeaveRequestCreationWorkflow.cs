using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.TenantSettings.AcademicYears;
using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[RemoteService(false)]
public class LeaveRequestCreationWorkflow(
	IEmployeeLeaveRepository employeeLeaveRepository,
	IEmployeeRepository employeeRepository,
	EmployeeLeaveManager employeeLeaveManager,
	LeaveValidationService leaveValidationService,
	IAcademicYearRepository academicYearRepository,
	IPayrollInputRevisionStore payrollFence,
	LeaveActorAccessService leaveActorAccessService,
	IEmployeeShiftWriteFence shiftFence,
	LeaveShiftCoverageService shiftCoverage)
	: ApplicationService
{
	public async Task<LeaveRequestCreatedDto> CreateAsync(
		Guid academicYearId,
		LeaveRequestCreateDto input,
		object? attachment,
		bool selfService = false)
	{
		var academicYear = await academicYearRepository.FindAsync(academicYearId)
			?? throw new EntityNotFoundException(typeof(AcademicYear), academicYearId);

		var start = input.StartDate.Date;
		var end = input.EndDate.Date;
		if (start < academicYear.StartDate.Date || end > academicYear.EndDate.Date)
		{
			throw new BusinessException(HRErrorCodes.LeaveDatesOutsideAcademicYear);
		}

		await payrollFence.LockAsync();
		var enabled = input.HalfDay && CurrentTenant.Id.HasValue && await shiftCoverage.IsEnabledAsync();
		var marked = enabled || input.ShiftHalf is not null || input.ConfirmedSchoolTimeZoneId is not null ||
			input.ConfirmedLeaveStart is not null || input.ConfirmedLeaveEnd is not null ||
			input.ConfirmedExpectedWorkStart is not null || input.ConfirmedExpectedWorkEnd is not null;
		Guid targetEmployeeId;
		bool enforceEmployeeTimingRules;
		HalfDayLeaveWindowResolver.Window? approvedWindow = null;
		LeaveShiftHalf? shiftHalf = null;
		if (marked)
		{
			targetEmployeeId = await leaveActorAccessService.ResolveMarkedCreateTargetAsync(input.ForEmployeeId, selfService);
			if (!input.HalfDay || input.HalfDaySession.HasValue && input.ShiftHalf is not null || start != end)
				throw new BusinessException(HRErrorCodes.LeaveHalfDayBoundaryInvalid);
			if (!enabled)
				throw new BusinessException(HRErrorCodes.LeaveHalfDayWritesDisabled);
			if (string.IsNullOrWhiteSpace(input.ShiftHalf))
				throw new BusinessException(HRErrorCodes.LeaveHalfDayClientRefreshRequired);

			shiftHalf = LeaveShiftCoverageService.ParseHalf(input.ShiftHalf);
			await shiftFence.LockAsync(targetEmployeeId);
			var date = DateOnly.FromDateTime(start);
			LeaveShiftCoverageService.EnsureConfirmationFields(input, date);
			approvedWindow = await shiftCoverage.ResolveAsync(targetEmployeeId, date, shiftHalf.Value);
			LeaveShiftCoverageService.Confirm(approvedWindow, input, date);
			enforceEmployeeTimingRules = selfService || targetEmployeeId == await leaveActorAccessService.FindMarkedSelfEmployeeIdAsync();
		}
		else
		{
			var actorContext = await leaveActorAccessService.ResolveContextAsync();
			targetEmployeeId = (selfService ? actorContext.ActorEmployeeId : input.ForEmployeeId ?? actorContext.ActorEmployeeId)
				?? throw new BusinessException(selfService ? HRErrorCodes.LeaveEmployeeNotFound : HRErrorCodes.LeaveTargetEmployeeRequired);
			await leaveActorAccessService.EnsureMayCreateLeaveOnBehalfAsync(targetEmployeeId, actorContext);
			enforceEmployeeTimingRules = selfService || !input.ForEmployeeId.HasValue || input.ForEmployeeId == actorContext.ActorEmployeeId;
		}

		var targetEmployee = await employeeRepository.FindAsync(targetEmployeeId)
			?? throw new EntityNotFoundException(typeof(Employee), targetEmployeeId);

		if ((targetEmployee.EmployeeStatusType ?? EmployeeStatusType.Active) != EmployeeStatusType.Active)
		{
			throw new BusinessException(HRErrorCodes.LeaveTargetEmployeeInactive);
		}

		if (string.IsNullOrWhiteSpace(input.PaidType))
		{
			throw new BusinessException(HRErrorCodes.LeavePolicyRuleNotFound)
				.WithData("paidType", "paidType is required.");
		}
		var paidType = LeavePolicyProjection.ParsePaidType(input.PaidType!);

		var attachmentBytes = await LeaveAttachmentProcessor.ExtractAttachmentBytesAsync(attachment);
		var resolved = await leaveValidationService.ValidateLeaveRequestAsync(
			targetEmployee.Id,
			paidType,
			input.StartDate,
			input.EndDate,
			input.HalfDay,
			academicYearId,
			enforceEmployeeTimingRules,
			hasAttachment: attachmentBytes is { Length: > 0 });

		var leave = await employeeLeaveManager.CreateAsync(
			targetEmployee.Id,
			resolved.LeavePolicy.Id,
			resolved.Rule.Id,
			resolved.Rule.PaidType,
			new DateTimeOffset(input.StartDate),
			new DateTimeOffset(input.EndDate),
			input.Reason,
			input.HalfDay,
			autoApprove: !resolved.Rule.RequiresApproval,
			approvedLeaveUnits: resolved.RequestedUnits,
			halfDaySession: input.HalfDaySession,
			shiftHalf: shiftHalf,
			approvedWindow: approvedWindow);

		if (attachmentBytes is { Length: > 0 })
		{
			leave.Attachment = attachmentBytes;
		}

		await employeeLeaveRepository.InsertAsync(leave, autoSave: true);

		return new LeaveRequestCreatedDto
		{
			Id = leave.Id,
			PublicId = leave.PublicId,
			Status = leave.Status == EmployeeLeaveStatusType.Approved ? "APPROVED" : "PENDING"
		};
	}
}
