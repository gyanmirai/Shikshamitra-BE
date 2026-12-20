using System;
using System.Globalization;
using System.Text.RegularExpressions;
using ShikshaMitra.HR.Employees;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public static partial class AttendancePunchEditProtection
{
	public static bool RequiresExplicitEdit(EmployeeAttendance? attendance, ApprovedAttendanceLeaveRow? leave) =>
		HasAcceptedAttendanceEvidence(attendance) || leave?.HasShiftRelativeEvidence == true;

	public static bool HasAcceptedAttendanceEvidence(EmployeeAttendance? attendance) => attendance is not null &&
		(attendance.AcceptedSchoolTimeZoneId is not null || attendance.CanonicalPunchAdopted == true ||
		 attendance.SchoolLocalTimeIn.HasValue || attendance.SchoolLocalTimeOut.HasValue ||
		 attendance.ResolvedPunchInUtc.HasValue || attendance.ResolvedPunchOutUtc.HasValue ||
		 HasAcceptedHalfDayContext(attendance));

	internal static bool HasAcceptedHalfDayContext(EmployeeAttendance? attendance) => attendance is not null &&
		(attendance.AcceptedHalfDayLeaveId.HasValue || attendance.AcceptedExpectedWorkStart.HasValue ||
		 attendance.AcceptedExpectedWorkEnd.HasValue || attendance.AcceptedHalfDayCaptureMode.HasValue ||
		 attendance.AcceptedHalfDayOutcome.HasValue);

	internal static AttendancePunchPairEdit ParsePair(AttendancePunchEditDto? inEdit, AttendancePunchEditDto? outEdit,
		bool legacyFieldsPresent, bool allowDatedClock = false)
	{
		if (legacyFieldsPresent || inEdit is null || outEdit is null)
			throw new BusinessException(HRErrorCodes.AttendancePunchEditInvalid);

		return new AttendancePunchPairEdit(ParseSide(inEdit, allowDatedClock), ParseSide(outEdit, allowDatedClock));
	}

	private static AttendancePunchSideEdit ParseSide(AttendancePunchEditDto edit, bool allowDatedClock) => edit.Operation switch
	{
		"keep" when !edit.HasValue => new(AttendancePunchOperation.Keep, null),
		"clear" when !edit.HasValue => new(AttendancePunchOperation.Clear, null),
		"replace" when edit.Value is string value && TryParsePlainClock(value, out var clock) =>
			new(AttendancePunchOperation.Replace, clock),
		"replace" when allowDatedClock && edit.Value is { Length: > 0 and <= 64 } dated &&
			AttendanceSchoolClockParser.IsDatedInput(dated) => new(AttendancePunchOperation.Replace, null, dated),
		_ => throw new BusinessException(HRErrorCodes.AttendancePunchEditInvalid)
	};

	internal static bool TryParsePlainClock(string value, out TimeOnly clock)
	{
		clock = default;
		return SchoolClock().IsMatch(value) && TimeOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out clock);
	}

	[GeneratedRegex(@"\A[0-9]{2}:[0-9]{2}(?::[0-9]{2}(?:\.[0-9]{1,6})?)?\z", RegexOptions.CultureInvariant)]
	private static partial Regex SchoolClock();
}

internal enum AttendancePunchOperation { Keep, Replace, Clear }

internal readonly record struct AttendancePunchSideEdit(AttendancePunchOperation Operation, TimeOnly? Clock, string? DatedValue = null);

internal readonly record struct AttendancePunchPairEdit(AttendancePunchSideEdit In, AttendancePunchSideEdit Out)
{
	public bool KeepsBoth => In.Operation == AttendancePunchOperation.Keep && Out.Operation == AttendancePunchOperation.Keep;
	public bool ClearsBoth => In.Operation == AttendancePunchOperation.Clear && Out.Operation == AttendancePunchOperation.Clear;
}
