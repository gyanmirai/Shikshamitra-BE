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

public partial class TakeAttendanceEntryWriter
{
	internal async Task<PreparedTakeAttendanceEntry> PrepareAsync(
		ParsedTakeAttendanceEntry parsedEntry,
		DateOnly dateOnly,
		UserScopeContext scope,
		IReadOnlyDictionary<Guid, Guid?> employeeStageMap,
		EmployeeAttendance? existing,
		IReadOnlyList<ApprovedAttendanceLeaveRow> approvedLeaves,
		AttendanceRecordSource? source = null,
		LockedAttendanceDay? batch = null)
	{
		var entry = parsedEntry.Entry;
		var normalizedRemarks = TakeAttendanceSaveEntryParser.TruncateForStorage(entry.Remarks, AttendanceRemarksMaxLength);
		var employee = batch is null
			? await employeeRepository.GetAsync(parsedEntry.EmployeeId)
			: batch.Employees.GetValueOrDefault(parsedEntry.EmployeeId)
				?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(Employee), parsedEntry.EmployeeId);

		Task<AttendanceSchoolTimeZoneSetting> ResolveZoneAsync(ApprovedAttendanceLeaveRow? leave) =>
			batch is not null && existing is null && leave is null ? batch.Zone.Value : timeZones.ResolveAsync(existing, leave);

		employeeStageMap.TryGetValue(parsedEntry.EmployeeId, out var assignmentStageId);
		var resolvedStageId = assignmentStageId ?? existing?.EducationMediumStageId;
		await LazyServiceProvider.LazyGetRequiredService<TakeAttendanceAccessService>()
			.EnsureEmployeeScopeAllowedAsync(scope, resolvedStageId);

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
		// On a holiday nobody is expected at work, so shift hours and late penalties do not apply.
		var holidayWork = parsedEntry.HolidayWorkReason;
		var edits = entry.HasPunchEdit ? AttendancePunchEditProtection.ParsePair(entry.InPunchEdit, entry.OutPunchEdit,
			entry.HasLegacyPunch, allowDatedClock: parsedEntry.FromImportLog || source == AttendanceRecordSource.Correction)
			: (AttendancePunchPairEdit?)null;
		if (edits is { KeepsBoth: true } && existing is not null && existing.HolidayWorkReason is null == holidayWork is null &&
			(!entry.HasStatusWire || parsedEntry.Status == existing.StatusType))
		{
			desired.Remarks = entry.HasRemarks ? normalizedRemarks : existing.Remarks;
			desired.HolidayWorkReason = holidayWork;
			return new PreparedTakeAttendanceEntry(employee, existing, desired, MetadataOnly: true, HolidayWorkReason: holidayWork);
		}

		if (approvedLeaves.Count > 0 && currentLeave?.HasShiftRelativeEvidence != true)
			throw ApprovedLeaveConflict(employee.Id, dateOnly, "legacyHalfDayUnresolved");

		// A holiday that became a working day needs a fresh evaluation, even when only the remarks were edited.
		var holidayWorkEnded = holidayWork is null && existing?.HolidayWorkReason is not null;
		var status = parsedEntry.Status ?? (holidayWorkEnded ? existing!.StatusType
			: throw new BusinessException(HRErrorCodes.AttendancePunchEditInvalid));
		if (holidayWork is not null)
		{
			// Absent is only a correction: it withdraws holiday work that was recorded by mistake.
			if (status == EmployeeAttendanceStatusType.FullDayLeave && existing is null)
				throw new BusinessException(HRErrorCodes.AttendanceHolidayWorkStatusInvalid)
					.WithData("employeeId", employee.Id).WithData("attendanceDate", dateOnly);
			desired.HolidayWorkReason = status == EmployeeAttendanceStatusType.FullDayLeave ? null : holidayWork;
		}
		var policies = await policyResolver.ResolveAsync(employee.Id, dateOnly.ToDateTime(TimeOnly.MinValue));
		if (existing is null) AttendanceManualCorrection.EnsureAllowed(policies.AttendancePolicy, false, employee.Id, dateOnly);
		var captureMode = policies.AttendancePolicy.CaptureMode;
		IReadOnlyList<string> warnings = [];
		if (edits is null)
		{
			if (captureMode != AttendanceCaptureMode.ManualStatus)
			{
				desired.TimeIn = parsedEntry.FromImportLog ? parsedEntry.LegacyIn : TakeAttendanceSaveEntryParser.TryParseTime(entry.InTime, dateOnly);
				desired.TimeOut = parsedEntry.FromImportLog ? parsedEntry.LegacyOut : TakeAttendanceSaveEntryParser.TryParseTime(entry.OutTime, dateOnly);
				if (!string.IsNullOrWhiteSpace(entry.InTime) || !string.IsNullOrWhiteSpace(entry.OutTime))
				{
					var zone = await ResolveZoneAsync(null);
					var arrival = AttendanceSchoolClockParser.ResolveSource(dateOnly, entry.InTime, desired.TimeIn, zone.Zone!);
					var departure = AttendanceSchoolClockParser.ResolveSource(dateOnly, entry.OutTime, desired.TimeOut, zone.Zone!);
					AttendancePunchEvidenceRules.Validate(arrival, departure, employee.Id, dateOnly, approvedHalfDay: false);
					desired.SchoolLocalTimeIn = arrival.SchoolClock;
					desired.SchoolLocalTimeOut = departure.SchoolClock;
					desired.ResolvedPunchInUtc = arrival.UtcInstant;
					desired.ResolvedPunchOutUtc = departure.UtcInstant;
					desired.CanonicalPunchAdopted = true;
					desired.AcceptedSchoolTimeZoneId = zone.Key;
				}
				if (holidayWork is null)
				{
					var evaluation = await WorkedTime.EvaluateEntryAsync(
						batch is null ? null : (policies, batch.Shifts, batch.History), employee, dateOnly,
						desired.TimeIn, desired.TimeOut,
						status, parsedEntry.MonthContext, schoolLocalArrival: desired.SchoolLocalTimeIn,
						schoolLocalDeparture: desired.SchoolLocalTimeOut,
						canonicalElapsed: desired.ResolvedPunchOutUtc - desired.ResolvedPunchInUtc);
					status = evaluation.Status;
					warnings = evaluation.Warnings;
				}
			}
		}
		else
		{
			var statusOnly = captureMode == AttendanceCaptureMode.ManualStatus;
			if (statusOnly && !edits.Value.ClearsBoth && !(holidayWorkEnded && edits.Value.KeepsBoth))
				throw new BusinessException(HRErrorCodes.AttendancePunchEditInvalid);

			var hasReplacement = edits.Value.In.Operation == AttendancePunchOperation.Replace ||
				edits.Value.Out.Operation == AttendancePunchOperation.Replace;
			var zone = protectedTarget || hasReplacement
				? await ResolveZoneAsync(currentLeave) : default;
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
				var approvedHalfDay = LazyServiceProvider.LazyGetRequiredService<ApprovedHalfDayAttendanceEvaluator>();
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
			else if (holidayWork is null && !statusOnly && !(punchIn.IsCanonical && punchOut.IsCanonical && punchOut.SchoolClock <= punchIn.SchoolClock))
			{
				var evaluation = await WorkedTime.EvaluateEntryAsync(
					batch is null ? null : (policies, batch.Shifts, batch.History), employee, dateOnly,
					desired.TimeIn, desired.TimeOut,
					status, parsedEntry.MonthContext, schoolLocalArrival: desired.SchoolLocalTimeIn,
					schoolLocalDeparture: desired.SchoolLocalTimeOut,
					canonicalElapsed: desired.ResolvedPunchOutUtc - desired.ResolvedPunchInUtc);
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
					? AttendanceSchoolClockParser.ResolveReplacement(dateOnly, clock, zone.Zone!, acceptCanonical: true)
					: ResolveDatedSide(edit.DatedValue!);
				return parsedEntry.FromImportLog
					? resolved with { LegacyValue = AttendanceImportSaveEntryParsing.NormalizeTimeForSave(originalValue, dateOnly) }
					: resolved;
			}

			AttendancePunchEvidence ResolveDatedSide(string value)
			{
				var resolved = AttendanceSchoolClockParser.ResolveSource(dateOnly, value, null, zone.Zone!);
				var legacy = new DateTimeOffset(dateOnly.ToDateTime(resolved.SchoolClock!.Value), TimeSpan.Zero);
				return resolved with { LegacyValue = legacy };
			}
		}

		desired.StatusType = status;
		desired.Source = source ?? ResolveManualSaveSource(captureMode, desired.TimeIn.HasValue || desired.TimeOut.HasValue);
		return AttendanceManualCorrection.Restrict(policies.AttendancePolicy,
			new PreparedTakeAttendanceEntry(employee, existing, desired, MetadataOnly: false, warnings, holidayWork));
	}
}
