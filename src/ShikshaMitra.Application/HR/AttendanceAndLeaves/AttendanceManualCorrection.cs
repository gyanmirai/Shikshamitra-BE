using System;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

/// <summary>What an attendance policy says about marks entered by hand.</summary>
public readonly record struct AttendanceCaptureRule(AttendanceCaptureMode Mode, bool ManualCorrectionAllowed)
{
	/// <summary>
	/// With manual correction off, a saved mark cannot be changed by hand. Staff whose marks come from devices
	/// cannot be marked by hand either, because every manual mark for them is a correction.
	/// </summary>
	public bool BlocksManualChange(bool hasSavedMark) =>
		!ManualCorrectionAllowed && (hasSavedMark || Mode == AttendanceCaptureMode.Integrated);
}

internal static class AttendanceManualCorrection
{
	internal static void EnsureAllowed(AttendancePolicy policy, bool hasSavedMark, Guid employeeId, DateOnly date)
	{
		if (!new AttendanceCaptureRule(policy.CaptureMode, policy.ManualCorrectionAllowed).BlocksManualChange(hasSavedMark)) return;
		throw new BusinessException(HRErrorCodes.AttendanceManualCorrectionNotAllowed)
			.WithData("employeeId", employeeId).WithData("attendanceDate", date);
	}

	/// <summary>Saving a page again resends saved marks. An unchanged mark keeps its evidence and is not a correction.</summary>
	internal static PreparedTakeAttendanceEntry Restrict(AttendancePolicy policy, PreparedTakeAttendanceEntry entry)
	{
		if (!policy.ManualCorrectionAllowed && entry.Existing is { } saved && IsUnchanged(saved, entry.Desired))
			return entry with { MetadataOnly = true };
		EnsureAllowed(policy, entry.Existing is not null, entry.Desired.EmployeeId, entry.Desired.AttendanceDate);
		return entry;
	}

	private static bool IsUnchanged(EmployeeAttendance saved, EmployeeAttendance desired) =>
		saved.StatusType == desired.StatusType && saved.TimeIn == desired.TimeIn && saved.TimeOut == desired.TimeOut &&
		(saved.SchoolLocalTimeIn is null || saved.SchoolLocalTimeIn == desired.SchoolLocalTimeIn) &&
		(saved.SchoolLocalTimeOut is null || saved.SchoolLocalTimeOut == desired.SchoolLocalTimeOut) &&
		saved.HolidayWorkReason is null == desired.HolidayWorkReason is null;
}
