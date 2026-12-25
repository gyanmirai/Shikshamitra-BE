using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;

public class AttendanceRegisterPunchCorrection(
	IEmployeeLeaveRepository leaveRepository,
	TakeAttendanceEntryWriter writer,
	HrPolicyResolver policyResolver,
	TakeAttendanceTeacherAvailabilitySyncService availability) : ITransientDependency
{
	internal static string? ReasonCode(BusinessException error) => error.Code switch
	{
		HRErrorCodes.AttendanceRegisterEditorRefreshRequired => "attendanceEditorRefreshRequired",
		HRErrorCodes.AttendanceTimeZoneUnavailable => "attendanceTimeZoneUnavailable",
		HRErrorCodes.AttendanceTimeZoneConflict => "attendanceTimeZoneConflict",
		HRErrorCodes.TakeAttendanceApprovedLeaveMutationNotAllowed when error.Data["reason"] is string reason => reason,
		_ => error.Code
	};

	internal static string Explain(BusinessException error) => error.Code switch
	{
		HRErrorCodes.AttendanceRegisterEditorRefreshRequired => "Refresh attendance before editing the punches or remarks.",
		HRErrorCodes.AttendanceTimeZoneUnavailable or HRErrorCodes.AttendanceTimeZoneConflict =>
			"The required school time zone could not be resolved.",
		HRErrorCodes.TakeAttendanceApprovedLeaveMutationNotAllowed => "Review approved leave and the dated shift before changing attendance.",
		HRErrorCodes.AttendancePunchEditInvalid or HRErrorCodes.AttendancePunchEvidenceIncompatible =>
			"Review the in and out punch edits before saving.",
		HRErrorCodes.AttendanceManualCorrectionNotAllowed => "The attendance policy does not allow manual corrections.",
		_ => "Attendance could not be corrected for this date."
	};

	internal async Task<PreparedTakeAttendanceEntry?> PrepareAsync(AttendanceRegisterAdjustmentRequest input,
		Guid employeeId, DateOnly date, Guid? stageId, EmployeeAttendance? existing, UserScopeContext scope)
	{
		var approved = await leaveRepository.GetApprovedAttendanceLeaveRowsForDateAsync([employeeId], date);
		if (approved.Any(leave => !leave.HalfDay))
			throw new BusinessException(HRErrorCodes.TakeAttendanceApprovedLeaveMutationNotAllowed)
				.WithData("reason", "approvedFullDayLeave");
		if (!input.HasPunchEdit)
		{
			if (AttendancePunchEditProtection.HasAcceptedAttendanceEvidence(existing) ||
				approved.Any(leave => leave.HasShiftRelativeEvidence))
				throw new BusinessException(HRErrorCodes.AttendanceRegisterEditorRefreshRequired);
			if (approved.Count > 0)
				throw new BusinessException(HRErrorCodes.TakeAttendanceApprovedLeaveMutationNotAllowed)
					.WithData("reason", "legacyHalfDayUnresolved");
			if (string.IsNullOrWhiteSpace(input.InTime) && string.IsNullOrWhiteSpace(input.OutTime))
			{
				var policies = await policyResolver.ResolveAsync(employeeId, date.ToDateTime(TimeOnly.MinValue));
				AttendanceManualCorrection.EnsureAllowed(policies.AttendancePolicy, existing is not null, employeeId, date);
				return null;
			}
		}
		EmployeeAttendanceStatusType? status = input.HasStatusWire
			? AttendanceRegisterAdjustmentMapper.ParseWireStatus(input.StatusWire!)
			: input.HasPunchEdit ? null : EmployeeAttendanceStatusType.Present;
		return await writer.PrepareAsync(new ParsedTakeAttendanceEntry(employeeId, input, status), date, scope,
			new Dictionary<Guid, Guid?> { [employeeId] = stageId }, existing, approved,
			AttendanceRecordSource.Correction);
	}

	internal async Task<TakeAttendanceSavedEntry> ApplyAsync(PreparedTakeAttendanceEntry prepared)
	{
		var saved = await writer.ApplyAsync(prepared);
		if (saved.AttendanceFactsChanged) await availability.SyncAsync(saved);
		return saved;
	}
}
