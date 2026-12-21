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

internal static partial class FrozenPayslipAttendanceReplay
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

}
