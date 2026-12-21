using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceImportPunchClassifier(
	HrAttendanceTimeZoneStore zones,
	HrPolicyResolver policies,
	EmployeeShiftResolver shifts,
	AttendancePolicyLateArrivalEvaluator late,
	ApprovedHalfDayAttendanceEvaluator evaluator) : ITransientDependency
{
	internal async Task<AttendanceImportReviewBasis> ReviewBasisAsync(Guid employeeId, DateOnly date,
		AttendanceImportedPunchFacts facts, AttendanceCaptureMode mode, IReadOnlyCollection<AttendancePolicyEvaluationPunchContext>? context)
	{
		var policy = (await policies.ResolveAsync(employeeId, date.ToDateTime(TimeOnly.MinValue))).AttendancePolicy;
		var shift = await shifts.FindAsync(employeeId, date);
		string? history = null;
		var clock = facts.Mode == AcceptedHalfDayCaptureMode.Timed ? facts.In.SchoolClock?.ToTimeSpan()
			: facts.In.LegacyValue?.UtcDateTime.TimeOfDay;
		var start = facts.WorkStart ?? shift?.StartTime;
		if (mode != AttendanceCaptureMode.ManualStatus && facts.In.IsPresent && facts.Out.IsPresent && start.HasValue &&
			clock.HasValue && (clock.Value - start.Value.ToTimeSpan()).TotalMinutes > policy.GraceTime)
			history = PayrollSubmissionEvidence.Fingerprint(await late.ReadPriorEvidenceAsync(employeeId, date, context));
		return new(policy.Id, policy.Version, shift?.StartTime, shift?.EndTime, history);
	}

	internal async Task<AttendanceImportedPunchFacts> ResolveAsync(Guid employeeId, DateOnly date,
		EmployeeAttendance? previous, IReadOnlyList<ApprovedAttendanceLeaveRow> approved,
		AttendanceRolloutSettings rollout, AttendanceCaptureMode mode, EmployeeAttendanceStatusType requested,
		AttendanceSourcePunch inPunch, AttendanceSourcePunch outPunch,
		IReadOnlyCollection<AttendancePolicyEvaluationPunchContext>? context = null)
	{
		var marked = approved.Any(leave => leave.HasShiftRelativeEvidence);
		var protectedAttendance = AttendancePunchEditProtection.HasAcceptedAttendanceEvidence(previous);
		if (approved.Any(leave => !leave.HalfDay) || marked && approved.Count != 1 ||
			(rollout.ShiftRelativeHalfDayWritesEnabled || protectedAttendance) && approved.Count > 0 && !marked)
			throw new BusinessException(HRErrorCodes.TakeAttendanceApprovedLeaveMutationNotAllowed);

		var statusOnly = mode == AttendanceCaptureMode.ManualStatus;
		var canonical = protectedAttendance || marked || rollout.CanonicalPunchWritesEnabled;
		var zone = protectedAttendance || marked || canonical && !statusOnly && (inPunch.IsPresent || outPunch.IsPresent)
			? await zones.ResolveAsync(previous, marked ? approved[0] : null)
			: default;

		var arrival = ReadSide(inPunch);
		var departure = ReadSide(outPunch);
		AttendancePunchEvidenceRules.Validate(arrival, departure, employeeId, date, approvedHalfDay: marked);
		var adopted = arrival.IsCanonical || departure.IsCanonical ? true : previous?.CanonicalPunchAdopted;
		if (!marked)
			return new AttendanceImportedPunchFacts(arrival, departure, zone.Key, adopted, null, null, null, null, null, null);

		var leave = approved[0];
		var window = await evaluator.ResolveCurrentWindowAsync(employeeId, date, leave, zone);
		var policy = (await policies.ResolveAsync(employeeId, date.ToDateTime(TimeOnly.MinValue))).AttendancePolicy;
		var (status, outcome) = await evaluator.EvaluateAsync(window, policy, arrival, departure, requested, statusOnly, context);
		return new AttendanceImportedPunchFacts(arrival, departure, zone.Key, adopted, leave.LeaveId,
			window.ExpectedWorkStart, window.ExpectedWorkEnd, outcome,
			statusOnly ? AcceptedHalfDayCaptureMode.StatusOnly : AcceptedHalfDayCaptureMode.Timed, status);

		AttendancePunchEvidence ReadSide(AttendanceSourcePunch punch)
		{
			if (statusOnly || !punch.IsPresent) return default;
			if (!canonical) return new AttendancePunchEvidence(punch.LegacyValue, null, null);
			if (punch.FileClock is TimeOnly clock)
				return AttendanceSchoolClockParser.ResolveReplacement(date, clock, zone.Zone!, acceptCanonical: true)
					with { LegacyValue = punch.LegacyValue };
			return AttendanceSchoolClockParser.ResolveSource(date, punch.SourceText, punch.LegacyValue, zone.Zone!);
		}
	}
}

public sealed record AttendanceImportReviewBasis(Guid PolicyId, int PolicyVersion, TimeOnly? ShiftStart, TimeOnly? ShiftEnd, string? LateHistoryDigest);

internal readonly record struct AttendanceSourcePunch(DateTimeOffset? LegacyValue, string? SourceText = null, TimeOnly? FileClock = null)
{
	public bool IsPresent => LegacyValue.HasValue || !string.IsNullOrWhiteSpace(SourceText) || FileClock.HasValue;
}

public sealed record AttendanceImportedPunchFacts(
	AttendancePunchEvidence In,
	AttendancePunchEvidence Out,
	string? Zone,
	bool? Adopted,
	Guid? LeaveId,
	TimeOnly? WorkStart,
	TimeOnly? WorkEnd,
	ApprovedHalfDayAttendanceOutcome? Outcome,
	AcceptedHalfDayCaptureMode? Mode,
	EmployeeAttendanceStatusType? HalfDayStatus)
{
	internal void ApplyTo(EmployeeAttendance row)
	{
		row.TimeIn = In.LegacyValue;
		row.TimeOut = Out.LegacyValue;
		row.SchoolLocalTimeIn = In.SchoolClock;
		row.SchoolLocalTimeOut = Out.SchoolClock;
		row.ResolvedPunchInUtc = In.UtcInstant;
		row.ResolvedPunchOutUtc = Out.UtcInstant;
		row.AcceptedSchoolTimeZoneId = Zone;
		row.CanonicalPunchAdopted = Adopted;
		row.AcceptedHalfDayLeaveId = LeaveId;
		row.AcceptedExpectedWorkStart = WorkStart;
		row.AcceptedExpectedWorkEnd = WorkEnd;
		row.AcceptedHalfDayOutcome = Outcome;
		row.AcceptedHalfDayCaptureMode = Mode;
	}
}
