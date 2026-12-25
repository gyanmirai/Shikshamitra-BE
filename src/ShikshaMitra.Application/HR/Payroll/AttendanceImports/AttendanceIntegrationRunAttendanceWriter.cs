using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.WorkShifts;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

[RemoteService(false)]
public partial class AttendanceIntegrationRunAttendanceWriter(
	IEmployeeAttendanceRepository employeeAttendanceRepository,
	TakeAttendanceEntryWriter entries,
	HrEmployeeScopeQueryService employeeScope,
	HrMediumStageScopeReader stageScope,
	IAcademicYearRepository academicYears,
	IPayrollInputRevisionStore payrollFence,
	IEmployeeShiftWriteFence shiftFence,
	AttendancePolicyWorkedTimeEvaluator workedTimeEvaluator,
	IEmployeeLeaveRepository leaveRepository,
	AttendanceImportPunchClassifier punchClassifier,
	AttendanceLatePenaltyReconciler latePenalties,
	TakeAttendanceTeacherAvailabilitySyncService availability)
	: ApplicationService, ITransientDependency
{
	private const int RowRemarksMaxLength = 512;

	public async Task<AttendanceIntegrationRunOutcome> UpsertAttendanceAndBuildImportRowsAsync(
		List<ParsedIntegrationRow> parsedRows, Guid batchId)
	{
		await payrollFence.LockAsync();
		await shiftFence.LockManyAsync(parsedRows.Select(row => row.Row.EmployeeId).Distinct().ToList());
		return await WriteUnderFenceAsync(parsedRows, batchId, null);
	}

	internal async Task<AttendanceIntegrationRunOutcome> WriteUnderFenceAsync(
		List<ParsedIntegrationRow> parsedRows, Guid batchId, AttendanceDeviceDay? device)
	{
		var employeeIds = parsedRows.Select(r => r.Row.EmployeeId).Distinct().ToList();
		// Device pairs have already been checked for existing marks under the employee locks.
		Dictionary<string, EmployeeAttendance> existingLookup = device == null
			? await LoadExistingAttendanceAsync(employeeIds, parsedRows)
			: [];
		await ValidateStagesAsync(parsedRows, existingLookup);
		var history = employeeIds.ToDictionary(id => id, _ => new List<AttendancePolicyEvaluationPunchContext>());
		var outcome = new AttendanceIntegrationRunOutcome();
		var punches = new List<AttendancePunchChange>();
		var saved = new List<TakeAttendanceSavedEntry>(parsedRows.Count);
		var inserts = new List<EmployeeAttendance>(parsedRows.Count);
		var dated = parsedRows.Select((row, index) => (row, index))
			.GroupBy(item => item.row.AttendanceDate).OrderBy(group => group.Key);
		foreach (var group in dated)
		{
			var staff = group.Select(item => item.row.Row.EmployeeId).Distinct().ToList();
			// The device caller owns its already validated day. Full-day files load each date once.
			using var loaded = device == null ? await entries.LoadLockedDayAsync(staff, group.Key) : null;
			var day = device?.Day ?? loaded!;
			var approved = (await leaveRepository.GetApprovedAttendanceLeaveRowsForDateAsync(staff, group.Key))
				.ToLookup(leave => leave.EmployeeId);
			foreach (var (parsedRow, index) in group.OrderBy(item => item.row.Row.EmployeeId))
			{
				var id = parsedRow.Row.EmployeeId;
				var policies = device?.Policies[id] ?? await day.Policies(id);
				var importRow = await UpsertAttendanceAndBuildImportRowAsync(
					parsedRow, batchId, index + 1, existingLookup, history[id], punches, saved, inserts,
					policies, day, approved[id].ToList());
				outcome.ImportRows.Add(importRow.Row);
				outcome.Created += importRow.Created ? 1 : 0;
				outcome.Replaced += importRow.Replaced ? 1 : 0;
			}
		}

		// Assign all new mark IDs before deriving timetable entries and reconciling later punches.
		if (inserts.Count > 0)
			await employeeAttendanceRepository.InsertManyAsync(inserts, autoSave: false);
		// A device batch only inserts one date. Its locked read already checked the rest of that month.
		if (device == null || device.HasLaterPunch)
			await latePenalties.ReconcileAsync(punches);
		await availability.SyncBatchAsync(saved);
		return outcome;
	}

	private async Task<Dictionary<string, EmployeeAttendance>> LoadExistingAttendanceAsync(
		List<Guid> employeeIds,
		List<ParsedIntegrationRow> parsedRows)
	{
		var dates = parsedRows.Select(r => r.AttendanceDate).ToList();
		var minDate = dates.Min();
		var maxDate = dates.Max();

		var attendanceQuery = await employeeAttendanceRepository.GetQueryableAsync();
		var existingRows = await AsyncExecuter.ToListAsync(
			attendanceQuery.Where(x =>
				employeeIds.Contains(x.EmployeeId) &&
				x.AttendanceDate >= minDate &&
				x.AttendanceDate <= maxDate));

		return existingRows.ToDictionary(x => BuildAttendanceKey(x.EmployeeId, x.AttendanceDate), x => x);
	}

	private async Task<AttendanceIntegrationImportRowOutcome> UpsertAttendanceAndBuildImportRowAsync(
		ParsedIntegrationRow parsedRow,
		Guid batchId,
		int rowNumber,
		Dictionary<string, EmployeeAttendance> existingLookup,
		List<AttendancePolicyEvaluationPunchContext> punchContext,
		List<AttendancePunchChange> punches,
		List<TakeAttendanceSavedEntry> saved,
		List<EmployeeAttendance> inserts,
		HrResolvedPolicies policies,
		TakeAttendanceEntryWriter.LockedAttendanceDay day,
		IReadOnlyList<ApprovedAttendanceLeaveRow> approved)
	{
		var row = parsedRow.Row;
		var dateOnly = parsedRow.AttendanceDate;
		var normalizedRemarks = AttendanceIntegrationRunParsing.Truncate(row.Remarks, RowRemarksMaxLength);
		var key = BuildAttendanceKey(row.EmployeeId, dateOnly);
		var action = existingLookup.ContainsKey(key) ? "replace" : "create";
		var captureMode = policies.AttendancePolicy.CaptureMode;
		if (!day.Employees.TryGetValue(row.EmployeeId, out var employee))
		{
			throw new BusinessException(HRErrorCodes.EmployeeNotFound)
				.WithData("employeeId", row.EmployeeId);
		}

		TakeAttendanceEntryWriter.EnsureEmployeeCanTakeAttendanceOnDate(employee, dateOnly);
		var tIn = AttendanceIntegrationRunParsing.NormalizeNullableOffset(row.TimeIn, dateOnly);
		var tOut = AttendanceIntegrationRunParsing.NormalizeNullableOffset(row.TimeOut, dateOnly);
		var status = row.Status;
		IReadOnlyList<string> warnings = [];
		var replaced = existingLookup.TryGetValue(key, out var existing);
		var facts = await punchClassifier.ResolveAsync(row.EmployeeId, dateOnly, existing, approved, captureMode,
			status, new AttendanceSourcePunch(tIn, row.TimeIn), new AttendanceSourcePunch(tOut, row.TimeOut), punchContext, day.Zone);
		if (facts.HalfDayStatus.HasValue)
			status = facts.HalfDayStatus.Value;
		else if (captureMode != AttendanceCaptureMode.ManualStatus)
		{
			var evaluation = await workedTimeEvaluator.EvaluateEntryAsync(
				(policies, day.Shifts, day.History),
				employee, dateOnly, tIn, tOut, status, punchContext,
				schoolLocalArrival: facts.In.SchoolClock,
				schoolLocalDeparture: facts.Out.SchoolClock,
				canonicalElapsed: facts.Out.UtcInstant - facts.In.UtcInstant);
			status = evaluation.Status;
			warnings = evaluation.Warnings;
		}

		var hadAcceptedHalf = AttendancePunchEditProtection.HasAcceptedHalfDayContext(existing);
		var attendance = existing ?? new EmployeeAttendance
		{
			TenantId = CurrentTenant.Id, EmployeeId = row.EmployeeId, AttendanceDate = dateOnly
		};
		punches.Add(new(attendance, AttendancePunchChange.Capture(existing)));
		facts.ApplyTo(attendance);
		attendance.StatusType = status;
		attendance.Source = AttendanceRecordSource.Integration;
		attendance.EducationMediumStageId = row.EducationMediumStageId ?? existing?.EducationMediumStageId;
		attendance.Remarks = normalizedRemarks;
		if (replaced)
			await employeeAttendanceRepository.UpdateAsync(attendance, autoSave: false);
		else
			inserts.Add(attendance);
		saved.Add(new TakeAttendanceSavedEntry(employee, attendance, HadAcceptedHalfDay: hadAcceptedHalf));
		punchContext.Add(AttendancePolicyEvaluationPunchContext.From(dateOnly, facts));

		return new AttendanceIntegrationImportRowOutcome(
			new AttendanceImportRow(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				batchId,
				rowNumber,
				action,
				row.AttendanceDate,
				string.Empty,
				null,
				null,
				row.TimeIn,
				row.TimeOut,
				status.ToString(),
				normalizedRemarks,
				[],
				[.. warnings],
				acceptedEmployeeId: row.EmployeeId),
			Created: !replaced,
			Replaced: replaced);
	}

	private static string BuildAttendanceKey(Guid employeeId, DateOnly attendanceDate) =>
		$"{employeeId:N}|{attendanceDate:yyyy-MM-dd}";

}
