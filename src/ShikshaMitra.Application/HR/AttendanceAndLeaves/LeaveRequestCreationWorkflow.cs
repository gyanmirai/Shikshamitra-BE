using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HostTenants;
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
	HrAvailabilityWriteGuard availability,
	AttendancePayrollWriteGuard payrollWriteGuard,
	PayrollSnapshotReviewInvalidator payrollReviews,
	LeaveActorAccessService leaveActorAccessService,
	IEmployeeShiftWriteFence shiftFence,
	LeaveShiftCoverageService shiftCoverage,
	LeaveWorkedDayGuard workedDays,
	HrNotificationCapture notifications)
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

		var marked = input.HalfDay || input.ConfirmedDate.HasValue || input.ShiftHalf is not null || input.ConfirmedSchoolTimeZoneId is not null ||
			input.ConfirmedLeaveStart is not null || input.ConfirmedLeaveEnd is not null ||
			input.ConfirmedExpectedWorkStart is not null || input.ConfirmedExpectedWorkEnd is not null;
		Guid targetEmployeeId;
		bool enforceEmployeeTimingRules;
		HalfDayLeaveWindowResolver.Window? approvedWindow = null;
		LeaveShiftHalf? shiftHalf = null;
		if (marked)
		{
			targetEmployeeId = await leaveActorAccessService.ResolveMarkedCreateTargetAsync(input.ForEmployeeId, selfService);
			await availability.LockAndEnsureAvailableAsync();
			if (!input.HalfDay || input.HalfDaySession.HasValue || start != end)
				throw new BusinessException(HRErrorCodes.LeaveHalfDayBoundaryInvalid);
			if (string.IsNullOrWhiteSpace(input.ShiftHalf))
				throw new BusinessException(HRErrorCodes.LeaveHalfDayClientRefreshRequired);

			shiftHalf = LeaveShiftCoverageService.ParseHalf(input.ShiftHalf);
			await shiftFence.LockAsync(targetEmployeeId);
			var date = DateOnly.FromDateTime(start);
			var confirmedDate = input.ConfirmedDate ?? date;
			LeaveShiftCoverageService.EnsureConfirmationFields(input, confirmedDate);
			approvedWindow = await shiftCoverage.ResolveAsync(targetEmployeeId, date, shiftHalf.Value);
			LeaveShiftCoverageService.Confirm(approvedWindow, input, confirmedDate);
			enforceEmployeeTimingRules = selfService || targetEmployeeId == await leaveActorAccessService.FindSelfEmployeeIdAsync();
		}
		else
		{
			var actorContext = await leaveActorAccessService.ResolveContextAsync();
			targetEmployeeId = (selfService ? actorContext.ActorEmployeeId : input.ForEmployeeId ?? actorContext.ActorEmployeeId)
				?? throw new BusinessException(selfService ? HRErrorCodes.LeaveEmployeeNotFound : HRErrorCodes.LeaveTargetEmployeeRequired);
			await leaveActorAccessService.EnsureMayCreateLeaveOnBehalfAsync(targetEmployeeId, actorContext);
			await availability.LockAndEnsureAvailableAsync();
			await shiftFence.LockAsync(targetEmployeeId);
			enforceEmployeeTimingRules = selfService || !input.ForEmployeeId.HasValue || input.ForEmployeeId == actorContext.ActorEmployeeId;
		}

		var targetEmployee = await employeeRepository.FindAsync(targetEmployeeId)
			?? throw new EntityNotFoundException(typeof(Employee), targetEmployeeId);

		if ((targetEmployee.EmployeeStatusType ?? EmployeeStatusType.Active) != EmployeeStatusType.Active)
		{
			throw new BusinessException(HRErrorCodes.LeaveTargetEmployeeInactive);
		}
		LeaveValidationService.EnsureWithinEmployment(targetEmployee, DateOnly.FromDateTime(start), DateOnly.FromDateTime(end));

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
			start,
			end,
			input.HalfDay,
			academicYearId,
			enforceEmployeeTimingRules,
			hasAttachment: attachmentBytes is { Length: > 0 });

		if (!resolved.Rule.RequiresApproval)
		{
			var (firstDay, lastDay) = (DateOnly.FromDateTime(start), DateOnly.FromDateTime(end));
			await payrollWriteGuard.EnsureLeaveEditableUnderFenceAsync(targetEmployee.Id, firstDay, lastDay);
			await workedDays.EnsureConfirmedAsync(targetEmployee.Id, firstDay, lastDay, input.HalfDay,
				resolved.Rule.PaidType, academicYearId, input.ConfirmedWorkedDates);
		}

		var leave = await employeeLeaveManager.CreateAsync(
			targetEmployee.Id,
			resolved.LeavePolicy.Id,
			resolved.Rule.Id,
			resolved.Rule.PaidType,
			new DateTimeOffset(start),
			new DateTimeOffset(end),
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
		if (leave.Status == EmployeeLeaveStatusType.Approved)
			await payrollReviews.InvalidateLeaveAsync(leave);
		await notifications.LeaveSubmittedAsync(leave);

		return new LeaveRequestCreatedDto
		{
			Id = leave.Id,
			PublicId = leave.PublicId,
			Status = leave.Status == EmployeeLeaveStatusType.Approved ? "APPROVED" : "PENDING"
		};
	}
}
