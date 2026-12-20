using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;

[RemoteService(false)]
public class TakeAttendanceEntryWriter(
	IRepository<Employee, Guid> employeeRepository,
	IEmployeeAttendanceRepository employeeAttendanceRepository,
	TakeAttendanceAccessService accessService,
	HrPolicyResolver policyResolver,
	AttendancePolicyWorkedTimeEvaluator workedTimeEvaluator,
	HrAttendanceTimeZoneStore timeZones,
	ApprovedHalfDayAttendanceEvaluator approvedHalfDay)
	: ApplicationService, ITransientDependency
{
	private const int AttendanceRemarksMaxLength = 512;

	internal async Task<PreparedTakeAttendanceEntry> PrepareAsync(
		ParsedTakeAttendanceEntry parsedEntry,
		DateOnly dateOnly,
		UserScopeContext scope,
		IReadOnlyDictionary<Guid, Guid?> employeeStageMap,
		EmployeeAttendance? existing,
		IReadOnlyList<ApprovedAttendanceLeaveRow> approvedLeaves,
		AttendanceRolloutSettings rollout,
		AttendanceRecordSource? source = null)
	{
		var entry = parsedEntry.Entry;
		var normalizedRemarks = TakeAttendanceSaveEntryParser.TruncateForStorage(entry.Remarks, AttendanceRemarksMaxLength);
		var employee = await employeeRepository.GetAsync(parsedEntry.EmployeeId);
		employeeStageMap.TryGetValue(parsedEntry.EmployeeId, out var assignmentStageId);
		var resolvedStageId = assignmentStageId ?? existing?.EducationMediumStageId;
		await accessService.EnsureEmployeeScopeAllowedAsync(scope, resolvedStageId);

		if (approvedLeaves.Any(leave => !leave.HalfDay))
			throw ApprovedLeaveConflict(employee.Id, dateOnly, "approvedFullDayLeave");
		EnsureEmployeeCanTakeAttendanceOnDate(employee, dateOnly);
		var currentLeave = approvedLeaves.Count == 1 ? approvedLeaves[0] : null;
		var protectedTarget = AttendancePunchEditProtection.RequiresExplicitEdit(existing, currentLeave) ||
			approvedLeaves.Any(leave => leave.HasShiftRelativeEvidence);
		if (!entry.HasPunchEdit && protectedTarget)
			throw new BusinessException(parsedEntry.FromImportLog ? HRErrorCodes.AttendanceImportEditorRefreshRequired
				: HRErrorCodes.TakeAttendanceEditorRefreshRequired)
				.WithData("employeeId", employee.Id).WithData("attendanceDate", dateOnly);

		var desired = new EmployeeAttendance
		{
			TenantId = CurrentTenant.Id, EmployeeId = employee.Id, AttendanceDate = dateOnly,
			EducationMediumStageId = resolvedStageId, Remarks = normalizedRemarks
		};
		var edits = entry.HasPunchEdit ? AttendancePunchEditProtection.ParsePair(entry.InPunchEdit, entry.OutPunchEdit,
			entry.HasLegacyPunch, allowDatedClock: parsedEntry.FromImportLog || source == AttendanceRecordSource.Correction)
			: (AttendancePunchPairEdit?)null;
		if (edits is { KeepsBoth: true } && existing is not null &&
			(!entry.HasStatusWire || parsedEntry.Status == existing.StatusType))
		{
			desired.Remarks = entry.HasRemarks ? normalizedRemarks : existing.Remarks;
			return new PreparedTakeAttendanceEntry(employee, existing, desired, MetadataOnly: true);
		}

		if (approvedLeaves.Count > 0 && currentLeave?.HasShiftRelativeEvidence != true)
			throw ApprovedLeaveConflict(employee.Id, dateOnly, "legacyHalfDayUnresolved");

		var status = parsedEntry.Status ?? throw new BusinessException(HRErrorCodes.AttendancePunchEditInvalid);
		var policies = await policyResolver.ResolveAsync(
			employee.Id,
			dateOnly.ToDateTime(TimeOnly.MinValue));
		var captureMode = policies.AttendancePolicy.CaptureMode;
		IReadOnlyList<string> warnings = [];
		if (edits is null)
		{
			if (captureMode != AttendanceCaptureMode.ManualStatus)
			{
				desired.TimeIn = parsedEntry.FromImportLog ? parsedEntry.LegacyIn : TakeAttendanceSaveEntryParser.TryParseTime(entry.InTime, dateOnly);
				desired.TimeOut = parsedEntry.FromImportLog ? parsedEntry.LegacyOut : TakeAttendanceSaveEntryParser.TryParseTime(entry.OutTime, dateOnly);
				var evaluation = await workedTimeEvaluator.EvaluateAsync(employee, dateOnly, desired.TimeIn, desired.TimeOut,
					status, parsedEntry.MonthContext);
				status = evaluation.Status;
				warnings = evaluation.Warnings;
			}
		}
		else
		{
			var statusOnly = captureMode == AttendanceCaptureMode.ManualStatus;
			if (statusOnly && !edits.Value.ClearsBoth)
				throw new BusinessException(HRErrorCodes.AttendancePunchEditInvalid);

			var acceptsCanonical = protectedTarget || rollout.CanonicalPunchWritesEnabled;
			var hasReplacement = edits.Value.In.Operation == AttendancePunchOperation.Replace ||
				edits.Value.Out.Operation == AttendancePunchOperation.Replace;
			var zone = protectedTarget || hasReplacement
				? await timeZones.ResolveAsync(existing, currentLeave) : default;
			var punchIn = ResolveSide(edits.Value.In, new(existing?.TimeIn, existing?.SchoolLocalTimeIn, existing?.ResolvedPunchInUtc), entry.InPunchEdit?.Value);
			var punchOut = ResolveSide(edits.Value.Out, new(existing?.TimeOut, existing?.SchoolLocalTimeOut, existing?.ResolvedPunchOutUtc), entry.OutPunchEdit?.Value);
			AttendancePunchEvidenceRules.Validate(punchIn, punchOut, employee.Id, dateOnly, currentLeave is not null);
			desired.TimeIn = punchIn.LegacyValue;
			desired.TimeOut = punchOut.LegacyValue;
			desired.SchoolLocalTimeIn = punchIn.SchoolClock;
			desired.SchoolLocalTimeOut = punchOut.SchoolClock;
			desired.ResolvedPunchInUtc = punchIn.UtcInstant;
			desired.ResolvedPunchOutUtc = punchOut.UtcInstant;
			desired.CanonicalPunchAdopted = punchIn.IsCanonical || punchOut.IsCanonical ? true : existing?.CanonicalPunchAdopted;
			desired.AcceptedSchoolTimeZoneId = protectedTarget || punchIn.IsCanonical || punchOut.IsCanonical ? zone.Key : null;
			if (currentLeave is not null)
			{
				var window = await approvedHalfDay.ResolveCurrentWindowAsync(employee.Id, dateOnly, currentLeave, zone);
				var evaluation = await approvedHalfDay.EvaluateAsync(window, policies.AttendancePolicy, punchIn, punchOut,
					status, statusOnly, parsedEntry.MonthContext);
				status = evaluation.Status;
				desired.AcceptedHalfDayLeaveId = currentLeave.LeaveId;
				desired.AcceptedExpectedWorkStart = window.ExpectedWorkStart;
				desired.AcceptedExpectedWorkEnd = window.ExpectedWorkEnd;
				desired.AcceptedHalfDayOutcome = evaluation.Outcome;
				desired.AcceptedHalfDayCaptureMode = statusOnly ? AcceptedHalfDayCaptureMode.StatusOnly : AcceptedHalfDayCaptureMode.Timed;
			}
			else if (!statusOnly && !(punchIn.IsCanonical && punchOut.IsCanonical && punchOut.SchoolClock <= punchIn.SchoolClock))
			{
				var evaluation = await workedTimeEvaluator.EvaluateAsync(employee, dateOnly, desired.TimeIn, desired.TimeOut,
					status, parsedEntry.MonthContext);
				status = evaluation.Status;
				warnings = evaluation.Warnings;
			}

			AttendancePunchEvidence ResolveSide(AttendancePunchSideEdit edit, AttendancePunchEvidence current, string? originalValue) => edit.Operation switch
			{
				AttendancePunchOperation.Keep => current,
				AttendancePunchOperation.Clear => default,
				_ => ResolveReplacement(edit, originalValue)
			};

			AttendancePunchEvidence ResolveReplacement(AttendancePunchSideEdit edit, string? originalValue)
			{
				var resolved = edit.Clock is TimeOnly clock
					? AttendanceSchoolClockParser.ResolveReplacement(dateOnly, clock, zone.Zone!, acceptsCanonical)
					: ResolveDatedSide(edit.DatedValue!);
				return parsedEntry.FromImportLog
					? resolved with { LegacyValue = AttendanceImportSaveEntryParsing.NormalizeTimeForSave(originalValue, dateOnly) }
					: resolved;
			}

			AttendancePunchEvidence ResolveDatedSide(string value)
			{
				var resolved = AttendanceSchoolClockParser.ResolveSource(dateOnly, value, null, zone.Zone!);
				var legacy = new DateTimeOffset(dateOnly.ToDateTime(resolved.SchoolClock!.Value), TimeSpan.Zero);
				return acceptsCanonical ? resolved with { LegacyValue = legacy } : new AttendancePunchEvidence(legacy, null, null);
			}
		}

		desired.StatusType = status;
		desired.Source = source ?? ResolveManualSaveSource(captureMode, desired.TimeIn.HasValue || desired.TimeOut.HasValue);
		return new PreparedTakeAttendanceEntry(employee, existing, desired, MetadataOnly: false, warnings);
	}

	internal async Task<TakeAttendanceSavedEntry> ApplyAsync(PreparedTakeAttendanceEntry entry)
	{
		if (entry.Existing is not { } existing)
		{
			await employeeAttendanceRepository.InsertAsync(entry.Desired, autoSave: false);
			return new TakeAttendanceSavedEntry(entry.Employee, entry.Desired);
		}

		var desired = entry.Desired;
		if (entry.MetadataOnly)
		{
			existing.Remarks = desired.Remarks;
			return new TakeAttendanceSavedEntry(entry.Employee, existing, AttendanceFactsChanged: false);
		}

		var hadAcceptedHalfDay = AttendancePunchEditProtection.HasAcceptedHalfDayContext(existing);
		existing.StatusType = desired.StatusType;
		existing.Source = desired.Source;
		existing.TimeIn = desired.TimeIn;
		existing.TimeOut = desired.TimeOut;
		existing.SchoolLocalTimeIn = desired.SchoolLocalTimeIn;
		existing.SchoolLocalTimeOut = desired.SchoolLocalTimeOut;
		existing.ResolvedPunchInUtc = desired.ResolvedPunchInUtc;
		existing.ResolvedPunchOutUtc = desired.ResolvedPunchOutUtc;
		existing.CanonicalPunchAdopted = desired.CanonicalPunchAdopted;
		existing.AcceptedSchoolTimeZoneId = desired.AcceptedSchoolTimeZoneId;
		existing.AcceptedHalfDayLeaveId = desired.AcceptedHalfDayLeaveId;
		existing.AcceptedExpectedWorkStart = desired.AcceptedExpectedWorkStart;
		existing.AcceptedExpectedWorkEnd = desired.AcceptedExpectedWorkEnd;
		existing.AcceptedHalfDayOutcome = desired.AcceptedHalfDayOutcome;
		existing.AcceptedHalfDayCaptureMode = desired.AcceptedHalfDayCaptureMode;
		existing.EducationMediumStageId = desired.EducationMediumStageId;
		existing.Remarks = desired.Remarks;
		await employeeAttendanceRepository.UpdateAsync(existing, autoSave: false);
		return new TakeAttendanceSavedEntry(entry.Employee, existing, HadAcceptedHalfDay: hadAcceptedHalfDay);
	}

	private static BusinessException ApprovedLeaveConflict(Guid employeeId, DateOnly date, string reason) =>
		new BusinessException(HRErrorCodes.TakeAttendanceApprovedLeaveMutationNotAllowed)
			.WithData("employeeId", employeeId).WithData("attendanceDate", date).WithData("reason", reason);

	private static void EnsureEmployeeCanTakeAttendanceOnDate(
		Employee employee,
		DateOnly attendanceDate)
	{
		var effectiveStartDate = employee.DateOfJoining
			?? DateOnly.FromDateTime(employee.CreationTime.Date);

		if (effectiveStartDate <= attendanceDate && IsEmployeeAttendanceEligibleOnDate(employee, attendanceDate))
		{
			return;
		}

		throw new BusinessException(HRErrorCodes.TakeAttendanceEmployeeNotActiveOnDate)
			.WithData("employeeId", employee.Id)
			.WithData("attendanceDate", attendanceDate)
			.WithData("effectiveStartDate", effectiveStartDate);
	}

	private static bool IsEmployeeAttendanceEligibleOnDate(Employee employee, DateOnly attendanceDate)
	{
		return EmployeeLifecycleEligibility.IsAttendanceEligibleOnDate(
			employee.EmployeeStatusType,
			employee.StatusEffectiveDate,
			attendanceDate);
	}

	private static AttendanceRecordSource ResolveManualSaveSource(
		AttendanceCaptureMode captureMode,
		bool hasAnyTime)
	{
		if (captureMode == AttendanceCaptureMode.ManualStatus)
		{
			return AttendanceRecordSource.Manual;
		}

		if (captureMode == AttendanceCaptureMode.Integrated)
		{
			return AttendanceRecordSource.Correction;
		}

		return hasAnyTime ? AttendanceRecordSource.ManualTime : AttendanceRecordSource.Manual;
	}
}

internal sealed record PreparedTakeAttendanceEntry(Employee Employee, EmployeeAttendance? Existing,
	EmployeeAttendance Desired, bool MetadataOnly, IReadOnlyList<string>? Warnings = null);
