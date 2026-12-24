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
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

[RemoteService(false)]
public class AttendanceIntegrationRunAttendanceWriter(
	IEmployeeAttendanceRepository employeeAttendanceRepository,
	IRepository<Employee, Guid> employeeRepository,
	HrEmployeeScopeQueryService employeeScope,
	HrMediumStageScopeReader stageScope,
	IAcademicYearRepository academicYears,
	AttendanceCaptureModeLookupResolver captureModeLookupResolver,
	AttendancePolicyWorkedTimeEvaluator workedTimeEvaluator,
	IEmployeeLeaveRepository leaveRepository,
	AttendanceImportPunchClassifier punchClassifier,
	AttendanceLatePenaltyReconciler latePenalties,
	TakeAttendanceTeacherAvailabilitySyncService availability)
	: ApplicationService, ITransientDependency
{
	private const int RowRemarksMaxLength = 512;

	public async Task<AttendanceIntegrationRunOutcome> UpsertAttendanceAndBuildImportRowsAsync(
		List<ParsedIntegrationRow> parsedRows,
		Guid batchId)
	{
		var employeeIds = parsedRows.Select(r => r.Row.EmployeeId).Distinct().ToList();
		var employeeById = await LoadEmployeesAsync(employeeIds);
		var existingLookup = await LoadExistingAttendanceAsync(employeeIds, parsedRows);
		await ValidateStagesAsync(parsedRows, existingLookup);
		var history = employeeIds.ToDictionary(id => id, _ => new List<AttendancePolicyEvaluationPunchContext>());
		var captureModeLookup = await captureModeLookupResolver.ResolveForPairsAsync(
			parsedRows.Select(x => (x.Row.EmployeeId, x.AttendanceDate)));
		var approved = new List<(DateOnly Date, ApprovedAttendanceLeaveRow Leave)>();
		foreach (var group in parsedRows.GroupBy(row => row.AttendanceDate))
			approved.AddRange((await leaveRepository.GetApprovedAttendanceLeaveRowsForDateAsync(
				group.Select(row => row.Row.EmployeeId).Distinct().ToList(), group.Key)).Select(leave => (group.Key, leave)));
		var approveLookup = approved.ToLookup(item => (item.Leave.EmployeeId, item.Date), item => item.Leave);
		var outcome = new AttendanceIntegrationRunOutcome();
		var punches = new List<AttendancePunchChange>();
		var saved = new List<TakeAttendanceSavedEntry>(parsedRows.Count);
		foreach (var (parsedRow, index) in parsedRows.Select((row, index) => (row, index))
			.OrderBy(item => item.row.AttendanceDate).ThenBy(item => item.row.Row.EmployeeId))
		{
			var earlier = history[parsedRow.Row.EmployeeId];
			captureModeLookup.TryGetValue((parsedRow.Row.EmployeeId, parsedRow.AttendanceDate), out var captureMode);
			var importRow = await UpsertAttendanceAndBuildImportRowAsync(
				parsedRow,
				batchId,
				index + 1,
				employeeById,
				existingLookup,
				earlier,
				punches,
				saved,
				captureMode,
				approveLookup[(parsedRow.Row.EmployeeId, parsedRow.AttendanceDate)].ToList());
			outcome.ImportRows.Add(importRow.Row);
			outcome.Created += importRow.Created ? 1 : 0;
			outcome.Replaced += importRow.Replaced ? 1 : 0;
		}

		await latePenalties.ReconcileAsync(punches);
		await availability.SyncBatchAsync(saved);
		return outcome;
	}

	private async Task ValidateStagesAsync(List<ParsedIntegrationRow> rows, Dictionary<string, EmployeeAttendance> existing)
	{
		var supplied = rows.Where(x => x.Row.EducationMediumStageId.HasValue).ToList();
		if (supplied.Count == 0)
			return;

		var assignments = await employeeScope.BuildEmployeeStageLookupAsync(supplied.Select(x => x.Row.EmployeeId));
		var stages = await stageScope.GetByStageIdsAsync(supplied.Select(x => x.Row.EducationMediumStageId!.Value).Distinct().ToList());
		var yearIds = stages.Values.Select(x => x.AcademicYearId).Distinct().ToList();
		var years = (await AsyncExecuter.ToListAsync((await academicYears.GetQueryableAsync())
			.Where(x => x.TenantId == CurrentTenant.Id && yearIds.Contains(x.Id))
			.Select(x => new { x.Id, x.StartDate, x.EndDate }))).ToDictionary(x => x.Id);
		foreach (var item in supplied)
		{
			var employee = item.Row.EmployeeId;
			var stage = item.Row.EducationMediumStageId!.Value;
			var date = item.AttendanceDate;
			var recorded = existing.GetValueOrDefault(BuildAttendanceKey(employee, date))?.EducationMediumStageId;
			if ((recorded.HasValue && recorded != stage) ||
				!assignments.TryGetValue(employee, out var assigned) || !assigned.Contains(stage) ||
				!stages.TryGetValue(stage, out var scope) || !years.TryGetValue(scope.AcademicYearId, out var year) ||
				date < DateOnly.FromDateTime(year.StartDate) || date > DateOnly.FromDateTime(year.EndDate))
				throw new BusinessException(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);
		}
	}

	private async Task<Dictionary<Guid, Employee>> LoadEmployeesAsync(List<Guid> employeeIds)
	{
		var employeeQuery = await employeeRepository.GetQueryableAsync();
		var employees = await AsyncExecuter.ToListAsync(employeeQuery.Where(x => employeeIds.Contains(x.Id)));
		return employees.ToDictionary(x => x.Id);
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
		Dictionary<Guid, Employee> employeeById,
		Dictionary<string, EmployeeAttendance> existingLookup,
		List<AttendancePolicyEvaluationPunchContext> punchContext,
		List<AttendancePunchChange> punches,
		List<TakeAttendanceSavedEntry> saved,
		AttendanceCaptureMode captureMode,
		IReadOnlyList<ApprovedAttendanceLeaveRow> approved)
	{
		var row = parsedRow.Row;
		var dateOnly = parsedRow.AttendanceDate;
		var normalizedRemarks = AttendanceIntegrationRunParsing.Truncate(row.Remarks, RowRemarksMaxLength);
		var key = BuildAttendanceKey(row.EmployeeId, dateOnly);
		var action = existingLookup.ContainsKey(key) ? "replace" : "create";
		if (!employeeById.TryGetValue(row.EmployeeId, out var employee))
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
			status, new AttendanceSourcePunch(tIn, row.TimeIn), new AttendanceSourcePunch(tOut, row.TimeOut), punchContext);
		if (facts.HalfDayStatus.HasValue)
			status = facts.HalfDayStatus.Value;
		else if (captureMode != AttendanceCaptureMode.ManualStatus)
		{
			var evaluation = await workedTimeEvaluator.EvaluateAsync(employee, dateOnly,
				tIn, tOut, status, punchContext,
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
			await employeeAttendanceRepository.InsertAsync(attendance, autoSave: false);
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
