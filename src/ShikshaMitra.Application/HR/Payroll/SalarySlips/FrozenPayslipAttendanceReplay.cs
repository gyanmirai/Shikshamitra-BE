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

internal sealed record FrozenAttendanceInputs(
	[property: JsonRequired] DateOnly Date,
	[property: JsonRequired] bool RecordPresent,
	[property: JsonRequired] EmployeeAttendanceStatusType? Intent,
	[property: JsonRequired] AttendancePunchEvidence In,
	[property: JsonRequired] AttendancePunchEvidence Out,
	[property: JsonRequired] bool UseOriginalArrivalRoles,
	[property: JsonRequired] FrozenLateRole CurrentDayLate,
	[property: JsonRequired] FrozenLateRole PriorDayLateHistory,
	[property: JsonRequired] FrozenLateRole MonthlyLateDeduction)
{
	public static FrozenAttendanceInputs From(FrozenPayrollDay day) => new(day.Date, day.RecordPresent, day.Status,
		day.In, day.Out, true, day.CurrentDayLate, day.PriorDayLateHistory, day.MonthlyLateDeduction);
}

internal sealed record FrozenAttendanceResult(
	[property: JsonRequired] DateOnly Date,
	[property: JsonRequired] EmployeeAttendanceStatusType? Classified,
	[property: JsonRequired] ApprovedHalfDayAttendanceOutcome? Outcome,
	[property: JsonRequired] decimal WorkCredit,
	[property: JsonRequired] bool CurrentDayLate,
	[property: JsonRequired] bool MonthlyLate);

internal sealed record FrozenAttendanceCandidate(
	[property: JsonRequired] int Version,
	[property: JsonRequired] Guid Root,
	[property: JsonRequired] int Revision,
	[property: JsonRequired] DateOnly? Boundary,
	[property: JsonRequired] IReadOnlyList<FrozenAttendanceInputs> Days,
	[property: JsonRequired] IReadOnlyList<FrozenAttendanceResult> Results);

internal static class FrozenPayslipAttendanceReplay
{
	private const int ReplayVersion = 1;

	internal static bool CanRestore(FrozenPayrollDay root) => root.RecordPresent && !root.UnresolvedHalfDayContext &&
		(root.Mode is null or FrozenAttendanceMode.CanonicalOrdinary or FrozenAttendanceMode.ApprovedHalfTimed);

	internal static FrozenAttendanceCandidate Initial(FrozenPayrollAttendanceBasis basis) =>
		Replay(basis, basis.Days.Select(FrozenAttendanceInputs.From).ToList(), 0);

	internal static FrozenAttendanceCandidate Read(FrozenPayrollAttendanceBasis basis, string json)
	{
		try
		{
			var saved = JsonSerializer.Deserialize<FrozenAttendanceCandidate>(json) ?? throw Conflict();
			if (saved.Version != ReplayVersion || saved.Root != basis.RootSourceDocumentId ||
				saved.Revision < 0 || saved.Days is null || saved.Results is null)
				throw Conflict();
			var recomputed = Replay(basis, saved.Days, saved.Revision);
			if (saved.Boundary != recomputed.Boundary || !saved.Days.SequenceEqual(recomputed.Days) ||
				!saved.Results.SequenceEqual(recomputed.Results)) throw Conflict();
			return recomputed;
		}
		catch (JsonException) { throw Conflict(); }
	}

	internal static FrozenAttendanceCandidate Edit(FrozenPayrollAttendanceBasis basis, FrozenAttendanceCandidate current,
		IReadOnlyList<PayslipCorrectionAttendanceEditDto> edits)
	{
		if (edits.Count > basis.Days.Count || edits.Any(edit => edit is null) ||
			edits.Select(edit => edit.Date).Distinct().Count() != edits.Count)
			throw Conflict();
		var submitted = edits.Select(edit => edit.Date).ToHashSet();
		if (basis.Days.Any(day => day.Mode.HasValue && !submitted.Contains(day.Date)))
			throw InvalidEdit();
		var rootByDate = basis.Days.ToDictionary(day => day.Date);
		var byDate = current.Days.ToDictionary(day => day.Date);
		var results = current.Results.ToDictionary(day => day.Date);
		foreach (var edit in edits)
		{
			if (!rootByDate.TryGetValue(edit.Date, out var root))
				throw Conflict();
			var prior = byDate[edit.Date];
			if (root.Mode.HasValue && !edit.HasPunchEdit ||
				edit.HasPunchEdit && (edit.HasLegacyPunch || edit.InPunchEdit is null || edit.OutPunchEdit is null ||
					edit.RecordPresent is null || !edit.HasStatus || edit.RecordPresent.Value != edit.Status.HasValue))
				throw InvalidEdit();
			var keepIn = edit.InPunchEdit is { Operation: "keep", HasValue: false };
			var keepOut = edit.OutPunchEdit is { Operation: "keep", HasValue: false };
			var classifiedStatus = results[edit.Date].Classified;
			if (root.Mode == FrozenAttendanceMode.ApprovedHalfNoAttendance || root.UnresolvedHalfDayContext || !root.EmploymentEligible)
			{
				if (!root.Mode.HasValue || !keepIn || !keepOut || edit.RecordPresent != prior.RecordPresent ||
					edit.Status != classifiedStatus)
					throw InvalidEdit();
				continue;
			}
			var present = edit.RecordPresent ?? (prior.RecordPresent || edit.Status.HasValue);
			if (root.Mode.HasValue && !present)
				throw InvalidEdit();
			var status = !present ? null : edit.Status == classifiedStatus && prior.RecordPresent
				? prior.Intent : edit.Status ?? prior.Intent ?? throw Conflict();
			if (status.HasValue && !Enum.IsDefined(status.Value)) throw Conflict();
			if (root.Mode == FrozenAttendanceMode.ApprovedHalfStatusOnly && (!keepIn || !keepOut))
				throw InvalidEdit();
			var arrival = edit.HasPunchEdit ? Resolve(root, prior.In, root.In, edit.InPunchEdit!) :
				edit.HasLegacyPunch ? Legacy(edit.TimeIn) : prior.In;
			var departure = edit.HasPunchEdit ? Resolve(root, prior.Out, root.Out, edit.OutPunchEdit!) :
				edit.HasLegacyPunch ? Legacy(edit.TimeOut) : prior.Out;
			if (!present && (arrival.IsPresent || departure.IsPresent)) throw Conflict();
			var useOriginalArrivalRoles = prior.UseOriginalArrivalRoles;
			if (edit.HasPunchEdit && edit.InPunchEdit!.Operation != "keep")
				useOriginalArrivalRoles = edit.InPunchEdit.Operation == "restoreOriginal";
			else if (!SameEvidence(arrival, prior.In))
				useOriginalArrivalRoles = false;
			byDate[edit.Date] = prior with
			{
				RecordPresent = present, Intent = status, In = arrival, Out = departure,
				UseOriginalArrivalRoles = useOriginalArrivalRoles
			};
		}
		var candidate = Replay(basis, byDate.Values.OrderBy(day => day.Date).ToList(), current.Revision);
		return candidate.Days.SequenceEqual(current.Days) ? current : candidate with { Revision = checked(current.Revision + 1) };
	}

	private static FrozenAttendanceCandidate Replay(FrozenPayrollAttendanceBasis basis,
		IReadOnlyList<FrozenAttendanceInputs> requested, int revision)
	{
		if (requested.Count != basis.Days.Count) throw Conflict();
		var rootId = basis.RootSourceDocumentId ?? throw Conflict();
		var normalized = new List<FrozenAttendanceInputs>(requested.Count);
		var results = new List<FrozenAttendanceResult>(requested.Count);
		DateOnly? boundary = null;
		for (var index = 0; index < basis.Days.Count; index++)
		{
			var root = basis.Days[index];
			var original = FrozenAttendanceInputs.From(root);
			var input = requested[index];
			if (input is null || input.Date != root.Date || input.RecordPresent != input.Intent.HasValue ||
				input.Intent is { } status && !Enum.IsDefined(status) || !input.RecordPresent && (input.In.IsPresent || input.Out.IsPresent) ||
				input.CurrentDayLate is not { IsValid: true } || input.PriorDayLateHistory is not { IsValid: true } ||
				input.MonthlyLateDeduction is not { IsValid: true })
				throw Conflict();
			input = WithLateRoles(root, input);
			if (!input.UseOriginalArrivalRoles && SameEvidence(input.In, root.In) &&
				input.CurrentDayLate == original.CurrentDayLate && input.PriorDayLateHistory == original.PriorDayLateHistory &&
				input.MonthlyLateDeduction == original.MonthlyLateDeduction)
				input = input with { UseOriginalArrivalRoles = true };
			var changed = input != original;
			if (changed && (root.Mode == FrozenAttendanceMode.ApprovedHalfNoAttendance || root.UnresolvedHalfDayContext || !root.EmploymentEligible))
				throw Conflict();
			if (changed)
			{
				AttendancePunchEvidenceRules.Validate(input.In, input.Out, basis.EmployeeId, input.Date,
					root.Mode == FrozenAttendanceMode.ApprovedHalfTimed);
				if (!input.In.IsCanonical && !input.Out.IsCanonical)
					PayslipCorrectionAttendanceRules.EnsureValidPunches(AsAttendance(basis, root, input, input.Intent));
				boundary ??= input.Date;
			}
			var canReplayDependentDay = !root.UnresolvedHalfDayContext && root.EmploymentEligible &&
				(root.Mode != FrozenAttendanceMode.ApprovedHalfTimed || input.In.IsPresent && input.Out.IsPresent);
			var (classified, outcome) = boundary.HasValue && (changed || canReplayDependentDay)
				? Classify(root, input, normalized) : (root.Status, root.Outcome);
			var work = Payroll.Services.PayrollAttendanceCalculator.GetPayableUnitsForStatus(
				classified ?? EmployeeAttendanceStatusType.FullDayLeave, root.MaximumPayableUnits);
			normalized.Add(input);
			results.Add(new(input.Date, classified, outcome, work,
				root.DailyPolicy is { } daily && IsLate(input.CurrentDayLate, daily.Grace),
				IsLate(input.MonthlyLateDeduction, basis.MonthlyPolicy.Grace)));
		}
		return new FrozenAttendanceCandidate(ReplayVersion, rootId, revision, boundary, normalized, results);
	}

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
