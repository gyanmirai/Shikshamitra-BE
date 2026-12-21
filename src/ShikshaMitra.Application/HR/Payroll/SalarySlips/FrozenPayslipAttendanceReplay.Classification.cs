using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

internal static partial class FrozenPayslipAttendanceReplay
{
	private static FrozenAttendanceInputs WithLateRoles(FrozenPayrollDay root, FrozenAttendanceInputs input)
	{
		if (input.UseOriginalArrivalRoles && !SameEvidence(input.In, root.In))
			throw Conflict();
		if (!root.EmploymentEligible || !input.RecordPresent || IsSentinel(input) ||
			root.Mode is FrozenAttendanceMode.ApprovedHalfStatusOnly or FrozenAttendanceMode.ApprovedHalfNoAttendance)
			return EmptyLate(input);
		if (root.Mode == FrozenAttendanceMode.ApprovedHalfTimed)
		{
			if (!input.In.IsCanonical || !input.Out.IsCanonical || input.Out.UtcInstant <= input.In.UtcInstant ||
				input.Out.SchoolClock <= input.In.SchoolClock)
				return EmptyLate(input);
			var role = FrozenLateRole.Create(input.In.SchoolClock, root.WorkStart);
			return input with { CurrentDayLate = role, PriorDayLateHistory = role, MonthlyLateDeduction = role };
		}
		if (input.UseOriginalArrivalRoles)
			return input with
			{
				CurrentDayLate = root.CurrentDayLate, PriorDayLateHistory = root.PriorDayLateHistory,
				MonthlyLateDeduction = root.MonthlyLateDeduction
			};
		var clock = input.In.SchoolClock ?? AsUtcClock(input.In.LegacyValue);
		var history = input.In.SchoolClock ?? AsSourceClock(input.In.LegacyValue);
		return input with
		{
			CurrentDayLate = FrozenLateRole.Create(clock, root.ShiftStart),
			PriorDayLateHistory = FrozenLateRole.Create(history, root.ShiftStart),
			MonthlyLateDeduction = FrozenLateRole.Create(clock, root.ShiftStart)
		};
	}

	private static bool SameEvidence(AttendancePunchEvidence left, AttendancePunchEvidence right) =>
		left == right && left.LegacyValue?.Offset == right.LegacyValue?.Offset;

	private static (EmployeeAttendanceStatusType? Status, ApprovedHalfDayAttendanceOutcome? Outcome) Classify(
		FrozenPayrollDay root, FrozenAttendanceInputs input, IReadOnlyList<FrozenAttendanceInputs> earlier)
	{
		if (!input.RecordPresent) return (null, null);
		var intent = input.Intent!.Value;
		if (root.Mode == FrozenAttendanceMode.ApprovedHalfStatusOnly)
		{
			if (input.In.IsPresent || input.Out.IsPresent) throw Conflict();
			return intent == EmployeeAttendanceStatusType.FullDayLeave
				? (intent, ApprovedHalfDayAttendanceOutcome.ConfirmedAbsent)
				: (EmployeeAttendanceStatusType.HalfDayLeave, ApprovedHalfDayAttendanceOutcome.Worked);
		}
		if (root.Mode != FrozenAttendanceMode.ApprovedHalfTimed)
			return (intent, null);
		if (!input.In.IsPresent && !input.Out.IsPresent && intent == EmployeeAttendanceStatusType.FullDayLeave)
			return (EmployeeAttendanceStatusType.FullDayLeave, ApprovedHalfDayAttendanceOutcome.ConfirmedAbsent);
		var policy = root.DailyPolicy ?? throw Conflict();
		if (!input.In.IsPresent || !input.Out.IsPresent)
		{
			if (!input.In.IsPresent && !input.Out.IsPresent || policy.MissingPunch == AttendanceMissingPunchBehavior.RequiresReview)
				throw new BusinessException(HRErrorCodes.AttendancePolicyEvaluationInvalidPunches);
			return (policy.MissingPunch == AttendanceMissingPunchBehavior.MarkHalfDay
				? EmployeeAttendanceStatusType.HalfDayLeave : EmployeeAttendanceStatusType.FullDayLeave, ApprovedHalfDayAttendanceOutcome.Incomplete);
		}
		var start = root.WorkStart!.Value;
		var end = root.WorkEnd!.Value;
		var overlap = Math.Min(end.Ticks, input.Out.SchoolClock!.Value.Ticks) - Math.Max(start.Ticks, input.In.SchoolClock!.Value.Ticks);
		if (overlap <= 0) return (EmployeeAttendanceStatusType.FullDayLeave, ApprovedHalfDayAttendanceOutcome.ConfirmedAbsent);
		var percentage = 100d * overlap / (end.Ticks - start.Ticks);
		var result = percentage >= policy.FullThreshold ? EmployeeAttendanceStatusType.Present
			: percentage >= policy.AbsentThreshold ? EmployeeAttendanceStatusType.HalfDayLeave : EmployeeAttendanceStatusType.FullDayLeave;
		return ApplyLate(result, input, policy, earlier) == EmployeeAttendanceStatusType.FullDayLeave
			? (EmployeeAttendanceStatusType.FullDayLeave, ApprovedHalfDayAttendanceOutcome.ObservedWorkNoCredit)
			: (EmployeeAttendanceStatusType.HalfDayLeave, ApprovedHalfDayAttendanceOutcome.Worked);
	}

	private static EmployeeAttendanceStatusType ApplyLate(EmployeeAttendanceStatusType status, FrozenAttendanceInputs input,
		FrozenAttendancePolicy? policy, IReadOnlyList<FrozenAttendanceInputs> earlier)
	{
		if (policy is null || !IsLate(input.CurrentDayLate, policy.Grace) ||
			earlier.Count(day => IsLate(day.PriorDayLateHistory, policy.Grace)) + 1 < Math.Max(policy.AllowedLate + 1, Math.Max(1, policy.PenaltyThreshold)))
			return status;
		return policy.Penalty switch
		{
			AttendancePenaltyType.DeductFullDay => EmployeeAttendanceStatusType.FullDayLeave,
			AttendancePenaltyType.DeductHalfDay when status == EmployeeAttendanceStatusType.Present => EmployeeAttendanceStatusType.HalfDayLeave,
			_ => status
		};
	}

	private static AttendancePunchEvidence Resolve(FrozenPayrollDay root, AttendancePunchEvidence prior,
		AttendancePunchEvidence original, AttendancePunchEditDto edit)
	{
		return edit.Operation switch
		{
			"keep" when !edit.HasValue => prior,
			"clear" when !edit.HasValue => default,
			"restoreOriginal" when !edit.HasValue && CanRestore(root) => original,
			"replace" when edit.Value is { Length: > 0 and <= 64 } value => Replace(root, value),
			_ => throw new BusinessException(HRErrorCodes.AttendancePunchEditInvalid)
		};
	}

	private static AttendancePunchEvidence Replace(FrozenPayrollDay root, string value)
	{
		var zone = HrAttendanceTimeZoneStore.TryResolve(root.SchoolTimeZoneId)
			?? throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
		var resolved = AttendanceSchoolClockParser.ResolveCorrectionReplacement(root.Date, value, zone);
		return resolved with { LegacyValue = new DateTimeOffset(root.Date.ToDateTime(resolved.SchoolClock!.Value), TimeSpan.Zero) };
	}

	internal static EmployeeAttendance AsAttendance(FrozenPayrollAttendanceBasis basis, FrozenPayrollDay root,
		FrozenAttendanceInputs day, EmployeeAttendanceStatusType? status) => new()
	{
		EmployeeId = basis.EmployeeId, TenantId = basis.TenantId, AttendanceDate = root.Date,
		StatusType = status ?? EmployeeAttendanceStatusType.FullDayLeave, TimeIn = day.In.LegacyValue, TimeOut = day.Out.LegacyValue,
		SchoolLocalTimeIn = day.In.SchoolClock, SchoolLocalTimeOut = day.Out.SchoolClock,
		ResolvedPunchInUtc = day.In.UtcInstant, ResolvedPunchOutUtc = day.Out.UtcInstant, AcceptedSchoolTimeZoneId = root.SchoolTimeZoneId,
		AcceptedHalfDayLeaveId = root.ApprovedLeaveId, AcceptedExpectedWorkStart = root.WorkStart, AcceptedExpectedWorkEnd = root.WorkEnd,
		AcceptedHalfDayCaptureMode = root.Mode == FrozenAttendanceMode.ApprovedHalfTimed ? AcceptedHalfDayCaptureMode.Timed
			: root.Mode == FrozenAttendanceMode.ApprovedHalfStatusOnly ? AcceptedHalfDayCaptureMode.StatusOnly : null
	};

	internal static string? Clock(TimeOnly? time) => time?.ToString("HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture);
	private static AttendancePunchEvidence Legacy(DateTimeOffset? stamp) => new(stamp, null, null);
	private static TimeOnly? AsUtcClock(DateTimeOffset? stamp) => stamp is { } accepted ? TimeOnly.FromDateTime(accepted.UtcDateTime) : null;
	private static TimeOnly? AsSourceClock(DateTimeOffset? stamp) => stamp is { } accepted ? TimeOnly.FromTimeSpan(accepted.TimeOfDay) : null;
	private static bool IsLate(FrozenLateRole role, int grace) => role.Eligible &&
		AttendancePolicyLateArrivalEvaluator.ExceedsGrace(role.ComparisonClock!.Value, role.ExpectedStart!.Value, grace);
	private static bool IsSentinel(FrozenAttendanceInputs day) => day.Intent == EmployeeAttendanceStatusType.FullDayLeave &&
		!day.In.IsCanonical && !day.Out.IsCanonical && AsSourceClock(day.In.LegacyValue) == TimeOnly.MinValue &&
		AsSourceClock(day.Out.LegacyValue) == TimeOnly.MinValue;
	private static FrozenAttendanceInputs EmptyLate(FrozenAttendanceInputs day) => day with
	{
		CurrentDayLate = new(false, null, null), PriorDayLateHistory = new(false, null, null), MonthlyLateDeduction = new(false, null, null)
	};
	private static BusinessException Conflict() => new(HRErrorCodes.PayslipConflict);
	private static BusinessException InvalidEdit() => new(HRErrorCodes.AttendancePunchEditInvalid);
}
