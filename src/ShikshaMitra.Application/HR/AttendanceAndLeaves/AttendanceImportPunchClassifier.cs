using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceImportPunchClassifier(IAbpLazyServiceProvider services)
	: ITransientDependency
{
	private HrAttendanceTimeZoneStore Zones => services.LazyGetRequiredService<HrAttendanceTimeZoneStore>();

	internal async Task<AttendanceImportReviewBasis> ReviewBasisAsync(
		TakeAttendanceEntryWriter.LockedAttendanceDay day, HrResolvedPolicies resolved, Guid employeeId, DateOnly date,
		AttendanceImportedPunchFacts facts, AttendanceCaptureMode mode, IReadOnlyCollection<AttendancePolicyEvaluationPunchContext>? context)
	{
		var policy = resolved.AttendancePolicy;
		var shift = day.Shifts.GetValueOrDefault(employeeId);
		string? history = null;
		var clock = facts.In.SchoolClock?.ToTimeSpan() ?? facts.In.LegacyValue?.UtcDateTime.TimeOfDay;
		var start = facts.WorkStart ?? shift?.StartTime;
		if (mode != AttendanceCaptureMode.ManualStatus && facts.In.IsPresent && facts.Out.IsPresent && start.HasValue &&
			clock.HasValue && (clock.Value - start.Value.ToTimeSpan()).TotalMinutes > policy.GraceTime)
		{
			var late = services.LazyGetRequiredService<AttendancePolicyLateArrivalEvaluator>();
			history = PayrollSubmissionEvidence.Fingerprint(await late.ReadPriorEvidenceAsync(
				employeeId, date, context, batch: await day.History.Value));
		}
		return new(policy.Id, policy.Version, shift?.StartTime, shift?.EndTime, history);
	}

	internal async Task<AttendanceImportedPunchFacts> ResolveAsync(Guid employeeId, DateOnly date,
		EmployeeAttendance? previous, IReadOnlyList<ApprovedAttendanceLeaveRow> approved,
		AttendanceCaptureMode mode, EmployeeAttendanceStatusType requested,
		AttendanceSourcePunch inPunch, AttendanceSourcePunch outPunch,
		IReadOnlyCollection<AttendancePolicyEvaluationPunchContext>? context = null,
		Lazy<Task<AttendanceSchoolTimeZoneSetting>>? schoolZone = null)
	{
		var marked = approved.Any(leave => leave.HasShiftRelativeEvidence);
		var protectedAttendance = AttendancePunchEditProtection.HasAcceptedAttendanceEvidence(previous);
		if (approved.Any(leave => !leave.HalfDay) || marked && approved.Count != 1 ||
			approved.Count > 0 && !marked)
			throw new BusinessException(HRErrorCodes.TakeAttendanceApprovedLeaveMutationNotAllowed);

		var statusOnly = mode == AttendanceCaptureMode.ManualStatus;
		var zone = protectedAttendance || marked
			? await Zones.ResolveAsync(previous, marked ? approved[0] : null)
			: !statusOnly && (inPunch.IsPresent || outPunch.IsPresent)
				? await (schoolZone?.Value ?? Zones.ResolveAsync(null, null))
				: default;

		var arrival = ReadSide(inPunch);
		var departure = ReadSide(outPunch);
		AttendancePunchEvidenceRules.Validate(arrival, departure, employeeId, date, approvedHalfDay: marked);
		var adopted = arrival.IsCanonical || departure.IsCanonical ? true : previous?.CanonicalPunchAdopted;
		if (!marked)
			return new AttendanceImportedPunchFacts(arrival, departure, zone.Key, adopted, null, null, null, null, null, null);

		var leave = approved[0];
		var evaluator = services.LazyGetRequiredService<ApprovedHalfDayAttendanceEvaluator>();
		var window = await evaluator.ResolveCurrentWindowAsync(employeeId, date, leave, zone);
		var policies = services.LazyGetRequiredService<HrPolicyResolver>();
		var policy = (await policies.ResolveAsync(employeeId, date.ToDateTime(TimeOnly.MinValue))).AttendancePolicy;
		var (status, outcome) = await evaluator.EvaluateAsync(window, policy, arrival, departure, requested, statusOnly, context);
		return new AttendanceImportedPunchFacts(arrival, departure, zone.Key, adopted, leave.LeaveId,
			window.ExpectedWorkStart, window.ExpectedWorkEnd, outcome,
			statusOnly ? AcceptedHalfDayCaptureMode.StatusOnly : AcceptedHalfDayCaptureMode.Timed, status);

		AttendancePunchEvidence ReadSide(AttendanceSourcePunch punch)
		{
			if (statusOnly || !punch.IsPresent) return default;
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
		row.HolidayWorkReason = null;
	}
}
