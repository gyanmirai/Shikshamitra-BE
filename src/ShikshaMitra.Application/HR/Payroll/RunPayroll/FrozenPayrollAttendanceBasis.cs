using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Policies;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

internal enum FrozenAttendanceMode { CanonicalOrdinary, ApprovedHalfTimed, ApprovedHalfStatusOnly, ApprovedHalfNoAttendance }

internal sealed record FrozenLateRole(
	[property: JsonRequired] bool Eligible, [property: JsonRequired] TimeOnly? ComparisonClock, [property: JsonRequired] TimeOnly? ExpectedStart)
{
	public static FrozenLateRole Create(TimeOnly? arrival, TimeOnly? start) =>
		arrival.HasValue && start.HasValue ? new(true, arrival, start) : new(false, null, null);

	public bool IsValid => Eligible ? ComparisonClock.HasValue && ExpectedStart.HasValue : ComparisonClock is null && ExpectedStart is null;
}

internal sealed record FrozenAttendancePolicy(
	[property: JsonRequired] Guid Id,
	[property: JsonRequired] int Version,
	[property: JsonRequired] AttendanceCaptureMode CaptureMode,
	[property: JsonRequired] double FullThreshold,
	[property: JsonRequired] double AbsentThreshold,
	[property: JsonRequired] AttendanceMissingPunchBehavior MissingPunch,
	[property: JsonRequired] int Grace,
	[property: JsonRequired] int AllowedLate,
	[property: JsonRequired] AttendancePenaltyType Penalty,
	[property: JsonRequired] int PenaltyThreshold,
	[property: JsonRequired] decimal? PenaltyDeduction,
	[property: JsonRequired] bool OvertimeEnabled,
	[property: JsonRequired] AttendanceOvertimeRate? OvertimeRate,
	[property: JsonRequired] int? MinimumOvertimeMinutes)
{
	[JsonIgnore]
	public bool HasValidEnums => Enum.IsDefined(CaptureMode) && Enum.IsDefined(MissingPunch) && Enum.IsDefined(Penalty) &&
		(OvertimeRate is null || Enum.IsDefined(OvertimeRate.Value));

	// AbsentThreshold is the worked percentage below which the day is absent. Earlier payslips replay the value they saved.
	public static FrozenAttendancePolicy From(AttendancePolicy policy) => new(policy.Id, policy.Version, policy.CaptureMode,
		policy.FullDayThresholdPercentage, policy.HalfDayThresholdPercentage, policy.MissingPunchBehavior, policy.GraceTime,
		policy.MaxLateAllowedPerMonth, policy.PenaltyType, policy.PenaltyCountThreshold, policy.PenaltyDeductionAmount,
		policy.OvertimeEnabled, policy.OvertimeRate, policy.MinOvertimeMinutes);
}

internal sealed record FrozenPayrollDay(
	[property: JsonRequired] DateOnly Date,
	[property: JsonRequired] FrozenAttendanceMode? Mode,
	[property: JsonRequired] bool RecordPresent,
	[property: JsonRequired] EmployeeAttendanceStatusType? Status,
	[property: JsonRequired] AttendancePunchEvidence In,
	[property: JsonRequired] AttendancePunchEvidence Out,
	[property: JsonRequired] string? SchoolTimeZoneId,
	[property: JsonRequired] bool UsesCurrentZone,
	[property: JsonRequired] bool UnresolvedHalfDayContext,
	[property: JsonRequired] bool EmploymentEligible,
	[property: JsonRequired] decimal MaximumPayableUnits,
	[property: JsonRequired] PayrollLeaveUnits? LeaveUnits,
	[property: JsonRequired] Guid? ApprovedLeaveId,
	[property: JsonRequired] TimeOnly? LeaveStart,
	[property: JsonRequired] TimeOnly? LeaveEnd,
	[property: JsonRequired] TimeOnly? WorkStart,
	[property: JsonRequired] TimeOnly? WorkEnd,
	[property: JsonRequired] ApprovedHalfDayAttendanceOutcome? Outcome,
	[property: JsonRequired] TimeOnly? ShiftStart,
	[property: JsonRequired] TimeOnly? ShiftEnd,
	[property: JsonRequired] FrozenAttendancePolicy? DailyPolicy,
	[property: JsonRequired] FrozenLateRole CurrentDayLate,
	[property: JsonRequired] FrozenLateRole PriorDayLateHistory,
	[property: JsonRequired] FrozenLateRole MonthlyLateDeduction,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool HolidayWork = false);

internal sealed record FrozenPayrollAttendanceBasis(
	[property: JsonRequired] int Version,
	[property: JsonRequired] Guid TenantId,
	[property: JsonRequired] Guid EmployeeId,
	[property: JsonRequired] Guid AcademicYearId,
	[property: JsonRequired] string Month,
	[property: JsonRequired] Guid InputRevision,
	[property: JsonRequired, JsonPropertyName("rootSourceDocumentId")] Guid? RootSourceDocumentId,
	[property: JsonRequired] decimal BasisDays,
	[property: JsonRequired] DayCalculationType DayCalculationMode,
	[property: JsonRequired] bool UsedDefaultDayCalculation,
	[property: JsonRequired] FrozenAttendancePolicy MonthlyPolicy,
	[property: JsonRequired] IReadOnlyList<FrozenPayrollDay> Days)
{
	public const int CurrentVersion = 2;

	public static FrozenPayrollAttendanceBasis? Read(int? requiredVersion, string? json)
	{
		if (requiredVersion is null && json is null) return null;
		if (requiredVersion != CurrentVersion || string.IsNullOrWhiteSpace(json)) throw Invalid();
		try
		{
			var basis = JsonSerializer.Deserialize<FrozenPayrollAttendanceBasis>(json) ?? throw Invalid();
			basis.Validate();
			return basis;
		}
		catch (JsonException)
		{
			throw Invalid();
		}
	}

	public static string? Digest(int? requiredVersion, string? json) =>
		Read(requiredVersion, json) is { } basis ? PayrollSubmissionEvidence.Fingerprint(basis) : null;

	public static string? SnapshotDigest(PayrollRunItemSnapshot snapshot) =>
		snapshot.CorrectionBasisJson is null ? null : Digest(snapshot.CorrectionBasisVersion, snapshot.CorrectionBasisJson);

	public static bool MatchesPreview(PayrollPreviewEmployee row, PayrollRunItemSnapshot snapshot, Guid revision)
	{
		if (row.TenantId != snapshot.TenantId || row.EmployeeId != snapshot.EmployeeId ||
			row.CorrectionBasisVersion != snapshot.CorrectionBasisVersion)
			return false;
		if (row.CorrectionBasisVersion is null)
			return row.CorrectionBasisDigest is null && snapshot.CorrectionBasisJson is null && snapshot.CorrectionBasisInputRevision is null;
		if (snapshot.CorrectionBasisInputRevision != revision) return false;
		if (snapshot.CorrectionBasisJson is null)
			return row.CorrectionBasisDigest is null && row.RegisterIssueCodes.Contains(IssueCodes.AttendanceCoverageReviewRequired);
		try
		{
			var basis = Read(snapshot.CorrectionBasisVersion, snapshot.CorrectionBasisJson)!;
			return basis.TenantId == snapshot.TenantId && basis.EmployeeId == snapshot.EmployeeId && basis.Month == snapshot.MonthYear &&
				basis.InputRevision == revision && basis.RootSourceDocumentId is null &&
				row.CorrectionBasisDigest == PayrollSubmissionEvidence.Fingerprint(basis);
		}
		catch (BusinessException) { return false; }
	}

	public static BusinessException Invalid() => new(HRErrorCodes.PayrollPreviewStale);

	public void Validate()
	{
		if (Version != CurrentVersion || TenantId == Guid.Empty || EmployeeId == Guid.Empty || AcademicYearId == Guid.Empty || InputRevision == Guid.Empty ||
			RootSourceDocumentId == Guid.Empty || MonthlyPolicy is not { HasValidEnums: true } || !Enum.IsDefined(DayCalculationMode) || BasisDays < 0m ||
			!DateOnly.TryParseExact(Month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first) ||
			Days is null || Days.Count != DateTime.DaysInMonth(first.Year, first.Month))
			throw Invalid();
		for (var index = 0; index < Days.Count; index++)
		{
			var day = Days[index];
			if (day is null || day.Date != first.AddDays(index) || day.RecordPresent != day.Status.HasValue ||
				day.Mode is { } mode && !Enum.IsDefined(mode) ||
				day.Status is { } status && !Enum.IsDefined(status) || day.Outcome is { } outcome && !Enum.IsDefined(outcome) ||
				day.MaximumPayableUnits is < 0m or > 1m ||
				day.In.IsPartial || day.Out.IsPartial || day.DailyPolicy is { HasValidEnums: false } ||
				day.In.IsCanonical && day.Out.IsCanonical && day.Out.UtcInstant <= day.In.UtcInstant ||
				day.CurrentDayLate is not { IsValid: true } || day.PriorDayLateHistory is not { IsValid: true } ||
				day.MonthlyLateDeduction is not { IsValid: true })
				throw Invalid();

			var approved = day.Mode is FrozenAttendanceMode.ApprovedHalfTimed or FrozenAttendanceMode.ApprovedHalfStatusOnly or
				FrozenAttendanceMode.ApprovedHalfNoAttendance;
			var hasPunch = day.In.IsPresent || day.Out.IsPresent;
			if ((day.Mode.HasValue || day.UsesCurrentZone) && string.IsNullOrWhiteSpace(day.SchoolTimeZoneId) ||
				day.Mode.HasValue && day.UsesCurrentZone ||
				!day.RecordPresent && hasPunch || (day.Mode is FrozenAttendanceMode.CanonicalOrdinary && !day.RecordPresent) ||
				day.Mode is null && (day.In.IsCanonical || day.Out.IsCanonical))
				throw Invalid();
			if (!approved)
			{
				if (day.ApprovedLeaveId.HasValue || day.LeaveStart.HasValue || day.LeaveEnd.HasValue ||
					day.WorkStart.HasValue || day.WorkEnd.HasValue || day.Outcome.HasValue)
					throw Invalid();
				continue;
			}
			var hasValidBounds = day.LeaveStart is TimeOnly absentStart && day.LeaveEnd is TimeOnly absentEnd &&
				day.WorkStart is TimeOnly workStart && day.WorkEnd is TimeOnly workEnd &&
				absentEnd > absentStart && workEnd > workStart && (absentEnd == workStart || workEnd == absentStart);
			if (!hasValidBounds || day.ApprovedLeaveId is null || day.ApprovedLeaveId == Guid.Empty || day.LeaveUnits is null)
				throw Invalid();
			if (day.Mode == FrozenAttendanceMode.ApprovedHalfNoAttendance && (day.RecordPresent || day.Outcome.HasValue) ||
				day.Mode != FrozenAttendanceMode.ApprovedHalfNoAttendance && (!day.RecordPresent || !day.Outcome.HasValue))
				throw Invalid();
			if (day.Mode == FrozenAttendanceMode.ApprovedHalfTimed)
			{
				if (day.DailyPolicy is null || day.In.IsPresent && !day.In.IsCanonical || day.Out.IsPresent && !day.Out.IsCanonical ||
					day.In.IsCanonical && day.Out.IsCanonical && day.Out.SchoolClock <= day.In.SchoolClock)
					throw Invalid();
			}
			else if (hasPunch || day.CurrentDayLate.Eligible || day.PriorDayLateHistory.Eligible || day.MonthlyLateDeduction.Eligible)
				throw Invalid();
		}
	}
}
