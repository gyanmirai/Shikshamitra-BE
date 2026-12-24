using Microsoft.Extensions.Caching.Distributed;
using ShikshaMitra.Common;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Caching;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Import;

[RemoteService(false)]
public class AttendanceImportConfirmWorkflow(
	IEmployeeAttendanceRepository employeeAttendanceRepository,
	IRepository<AttendanceImportBatch, Guid> attendanceImportBatchRepository,
	IDistributedCache<AttendanceImportPreviewCacheItem> previewCache,
	AttendanceCaptureModeLookupResolver captureModeLookupResolver,
	AttendanceImportScopeReader scopeReader,
	AttendanceImportBatchRecorder batchRecorder,
	IPayrollInputRevisionStore payrollFence,
	AttendancePayrollWriteGuard payrollWriteGuard,
	IEmployeeShiftWriteFence shiftFence,
	HrAvailabilityWriteGuard availabilityGuard,
	IHostTenantHrAvailabilityStore availabilityStore,
	IEmployeeLeaveRepository leaveRepository,
	IEmployeeRepository employeeRepository,
	AttendanceImportPunchClassifier punchClassifier,
	AttendancePolicyWorkedTimeEvaluator workedTimeEvaluator,
	AttendanceLatePenaltyReconciler latePenalties,
	TakeAttendanceAccessService access,
	TakeAttendanceTeacherAvailabilitySyncService availability)
	: ApplicationService
{
	public async Task<AttendanceImportConfirmResponseDto> ConfirmAsync(AttendanceImportConfirmRequestDto input)
	{
		using var tenantFilter = DataFilter.Enable<IMultiTenant>();
		var userId = CurrentUser.Id
			?? throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);

		var cacheKey = AttendanceImportPreviewCacheItem.GetKey(CurrentTenant.Id, input.PreviewToken);
		var cached = await ReadPreviewAsync(cacheKey, userId);
		var requested = cached.Rows.Select(x => (x.EmployeeId, x.AttendanceDate)).Distinct().ToList();
		await availabilityStore.EnsureSharedDatabaseAsync();
		await payrollFence.LockAsync();
		var importBatch = await attendanceImportBatchRepository.FindAsync(cached.ImportBatchId);
		if (importBatch == null || importBatch.ImportedByUserId != userId
			|| importBatch.Status != AttendanceImportBatchStatus.Preview
			|| importBatch.IsBatchLocked || importBatch.PreviewToken != input.PreviewToken)
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);
		if (!importBatch.PreviewTokenExpiresAt.HasValue || importBatch.PreviewTokenExpiresAt.Value <= Clock.Now)
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewExpired);

		await batchRecorder.EnsureFileNameIsUniqueForPayrollMonthAsync(importBatch.FileName, importBatch.PayrollMonthYear);
		var scope = await scopeReader.GetScopeAsync();
		var staffIds = requested.Select(row => row.EmployeeId).Distinct().ToList();
		foreach (var employeeId in staffIds.OrderBy(id => id))
			await shiftFence.LockAsync(employeeId);
		var targets = await scopeReader.ResolveAsync(scope, requested);
		if (targets.Count != requested.Count)
			throw new BusinessException(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);
		await access.EnsureIndependentImportAsync(staffIds);

		var availabilityRevision = await availabilityGuard.EnsureAvailableUnderFenceAsync();
		if (cached.Version != AttendanceImportPreviewCacheItem.CurrentVersion || cached.AvailabilityRevision != availabilityRevision)
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
		await payrollWriteGuard.EnsureEditableUnderFenceAsync(requested);
		var captureModeLookup = await captureModeLookupResolver.ResolveForPairsAsync(requested);
		var employees = (await AsyncExecuter.ToListAsync((await employeeRepository.GetQueryableAsync())
			.Where(employee => staffIds.Contains(employee.Id)))).ToDictionary(employee => employee.Id);
		var approved = new List<(DateOnly Date, ApprovedAttendanceLeaveRow Leave)>();
		foreach (var group in requested.GroupBy(row => row.AttendanceDate))
			approved.AddRange((await leaveRepository.GetApprovedAttendanceLeaveRowsForDateAsync(
				group.Select(row => row.EmployeeId).ToList(), group.Key)).Select(leave => (group.Key, leave)));
		var approvalLookup = approved.ToLookup(item => (item.Leave.EmployeeId, item.Date), item => item.Leave);
		var confirmedFacts = await VerifyAllRowsAsync(cached.Rows, targets, captureModeLookup, employees, approvalLookup, staffIds);
		var createdCount = 0;
		var replacedCount = 0;
		var punches = new List<AttendancePunchChange>();
		foreach (var row in cached.Rows)
		{
			var key = (row.EmployeeId, row.AttendanceDate);
			var target = targets[key];
			var facts = confirmedFacts[key];
			var existing = target.Attendance;
			var hadAcceptedHalf = AttendancePunchEditProtection.HasAcceptedHalfDayContext(existing);
			var attendance = existing ?? new EmployeeAttendance
			{
				TenantId = CurrentTenant.Id, EmployeeId = row.EmployeeId, AttendanceDate = row.AttendanceDate
			};
			punches.Add(new(attendance, AttendancePunchChange.Capture(existing)));
			facts.ApplyTo(attendance);
			attendance.StatusType = row.StatusType;
			attendance.Source = AttendanceRecordSource.CsvImport;
			attendance.EducationMediumStageId = target.StageId;
			attendance.Remarks = row.Remarks;
			if (existing is null)
			{
				await employeeAttendanceRepository.InsertAsync(attendance, autoSave: false);
				createdCount++;
			}
			else
			{
				await employeeAttendanceRepository.UpdateAsync(attendance, autoSave: false);
				replacedCount++;
			}
			if (facts.LeaveId.HasValue || hadAcceptedHalf)
				await availability.SyncAsync(new TakeAttendanceSavedEntry(employees[row.EmployeeId], attendance, HadAcceptedHalfDay: hadAcceptedHalf));
		}

		await latePenalties.ReconcileAsync(punches);
		importBatch.MarkConfirmed(cached.Rows.Count, createdCount, replacedCount, Clock.Now);
		await attendanceImportBatchRepository.UpdateAsync(importBatch, autoSave: true);

		CurrentUnitOfWork!.OnCompleted(() => previewCache.RemoveAsync(cacheKey, hideErrors: true));

		return new AttendanceImportConfirmResponseDto
		{
			ProcessedRows = cached.Rows.Count,
			CreatedCount = createdCount,
			ReplacedCount = replacedCount
		};
	}

	private async Task<AttendanceImportPreviewCacheItem> ReadPreviewAsync(string cacheKey, Guid userId)
	{
		var cached = await previewCache.GetAsync(cacheKey);
		if (cached == null)
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewExpired);

		if (cached.UserId != userId || cached.TenantId != CurrentTenant.Id)
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);

		if (cached.Rows.Count == 0)
			throw new BusinessException(HRErrorCodes.AttendanceImportNoValidRows);

		return cached;
	}

	// Replay in date order so each row sees the same earlier punches as the preview.
	private async Task<Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceImportedPunchFacts>> VerifyAllRowsAsync(
		List<AttendanceImportPreviewCacheRow> rows, Dictionary<(Guid, DateOnly), AttendanceImportTarget> targets,
		Dictionary<(Guid, DateOnly), AttendanceCaptureMode> captureModeLookup, Dictionary<Guid, Employee> employees,
		ILookup<(Guid, DateOnly), ApprovedAttendanceLeaveRow> approvalLookup, List<Guid> staffIds)
	{
		var context = staffIds.ToDictionary(id => id, _ => new List<AttendancePolicyEvaluationPunchContext>());
		var confirmedFacts = new Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceImportedPunchFacts>();
		foreach (var row in rows.OrderBy(row => row.AttendanceDate).ThenBy(row => row.EmployeeId))
		{
			var target = targets[(row.EmployeeId, row.AttendanceDate)];
			TakeAttendanceEntryWriter.EnsureEmployeeCanTakeAttendanceOnDate(employees[row.EmployeeId], row.AttendanceDate);
			var currentAction = target.AttendanceId.HasValue ? "replace" : "create";
			if (!target.IsEligible || row.Action != currentAction || row.ExistingAttendanceId != target.AttendanceId
				|| row.AttendanceLastModifiedAt != target.LastModifiedAt
				|| row.CaptureMode != captureModeLookup.GetValueOrDefault((row.EmployeeId, row.AttendanceDate)))
				throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
			var key = (row.EmployeeId, row.AttendanceDate);
			try
			{
				var facts = await punchClassifier.ResolveAsync(row.EmployeeId, row.AttendanceDate, target.Attendance,
					approvalLookup[key].ToList(), row.CaptureMode,
					row.PunchFacts is null ? row.StatusType : row.RequestedStatus,
					AttendanceImportPreviewRowEnricher.FilePunch(row.TimeIn), AttendanceImportPreviewRowEnricher.FilePunch(row.TimeOut),
					context[row.EmployeeId]);
				if (row.PunchFacts != facts)
					throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
				if (row.ReviewBasis != await punchClassifier.ReviewBasisAsync(row.EmployeeId, row.AttendanceDate, facts,
					row.CaptureMode, context[row.EmployeeId]))
					throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
				if (row.PunchFacts is not null && facts.HalfDayStatus is null && row.CaptureMode != AttendanceCaptureMode.ManualStatus)
				{
					var rerun = await workedTimeEvaluator.EvaluateAsync(employees[row.EmployeeId], row.AttendanceDate,
						row.TimeIn, row.TimeOut,
						row.RequestedStatus, context[row.EmployeeId], schoolLocalArrival: facts.In.SchoolClock,
						schoolLocalDeparture: facts.Out.SchoolClock,
						canonicalElapsed: facts.Out.UtcInstant - facts.In.UtcInstant);
					if (rerun.Status != row.StatusType) throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
				}
				confirmedFacts.Add(key, facts);
				context[row.EmployeeId].Add(AttendancePolicyEvaluationPunchContext.From(row.AttendanceDate, facts));
			}
			catch (BusinessException error) when (error.Code is not HRErrorCodes.AttendanceTimeZoneUnavailable and not HRErrorCodes.AttendanceTimeZoneConflict
				and not HRErrorCodes.AttendanceImportPreviewStale)
			{
				throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
			}
		}

		return confirmedFacts;
	}
}
