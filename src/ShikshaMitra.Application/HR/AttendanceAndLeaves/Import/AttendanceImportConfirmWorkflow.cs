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
	TakeAttendanceEntryWriter entries,
	AttendanceImportScopeReader scopeReader,
	AttendanceImportBatchRecorder batchRecorder,
	IPayrollInputRevisionStore payrollFence,
	AttendancePayrollWriteGuard payrollWriteGuard,
	IEmployeeShiftWriteFence shiftFence,
	HrAvailabilityWriteGuard availabilityGuard,
	IHostTenantHrAvailabilityStore availabilityStore,
	IEmployeeLeaveRepository leaveRepository,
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
		await shiftFence.LockManyAsync(staffIds);
		var targets = await scopeReader.ResolveAsync(scope, requested);
		if (targets.Count != requested.Count)
			throw new BusinessException(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);
		await access.EnsureIndependentImportAsync(staffIds);

		var availabilityRevision = await availabilityGuard.EnsureAvailableUnderFenceAsync();
		if (cached.Version != AttendanceImportPreviewCacheItem.CurrentVersion || cached.AvailabilityRevision != availabilityRevision)
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
		await payrollWriteGuard.EnsureEditableUnderFenceAsync(requested);
		var verified = await VerifyAllRowsAsync(cached.Rows, targets, staffIds);
		var created = new List<EmployeeAttendance>();
		var replaced = new List<EmployeeAttendance>();
		var sync = new List<TakeAttendanceSavedEntry>();
		var punches = new List<AttendancePunchChange>();
		foreach (var row in cached.Rows)
		{
			var key = (row.EmployeeId, row.AttendanceDate);
			var target = targets[key];
			var (employee, facts) = verified[key];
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
			(existing is null ? created : replaced).Add(attendance);
			sync.Add(new TakeAttendanceSavedEntry(employee, attendance, HadAcceptedHalfDay: hadAcceptedHalf));
		}

		if (created.Count > 0)
			await employeeAttendanceRepository.InsertManyAsync(created, autoSave: false);
		if (replaced.Count > 0)
			await employeeAttendanceRepository.UpdateManyAsync(replaced, autoSave: false);
		await availability.SyncBatchAsync(sync);
		await latePenalties.ReconcileAsync(punches);
		importBatch.MarkConfirmed(cached.Rows.Count, created.Count, replaced.Count, Clock.Now);
		await attendanceImportBatchRepository.UpdateAsync(importBatch, autoSave: true);

		CurrentUnitOfWork!.OnCompleted(() => previewCache.RemoveAsync(cacheKey, hideErrors: true));

		return new AttendanceImportConfirmResponseDto
		{
			ProcessedRows = cached.Rows.Count,
			CreatedCount = created.Count,
			ReplacedCount = replaced.Count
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
	private async Task<Dictionary<(Guid, DateOnly), (IAttendanceEmployee, AttendanceImportedPunchFacts)>> VerifyAllRowsAsync(
		List<AttendanceImportPreviewCacheRow> rows, Dictionary<(Guid, DateOnly), AttendanceImportTarget> targets,
		List<Guid> staffIds)
	{
		var context = staffIds.ToDictionary(id => id, _ => new List<AttendancePolicyEvaluationPunchContext>());
		var verified = new Dictionary<(Guid, DateOnly), (IAttendanceEmployee, AttendanceImportedPunchFacts)>();
		foreach (var group in rows.GroupBy(row => row.AttendanceDate).OrderBy(group => group.Key))
		{
			var staff = group.Select(row => row.EmployeeId).Distinct().ToList();
			using var day = await entries.LoadLockedDayAsync(staff, group.Key);
			var approved = (await leaveRepository.GetApprovedAttendanceLeaveRowsForDateAsync(staff, group.Key))
				.ToLookup(leave => leave.EmployeeId);
			foreach (var row in group.OrderBy(row => row.EmployeeId))
			{
				var target = targets[(row.EmployeeId, row.AttendanceDate)];
				var employee = day.Employees[row.EmployeeId];
				var policies = await day.Policies(row.EmployeeId);
				TakeAttendanceEntryWriter.EnsureEmployeeCanTakeAttendanceOnDate(employee, row.AttendanceDate);
				var currentAction = target.AttendanceId.HasValue ? "replace" : "create";
				if (!target.IsEligible || row.Action != currentAction || row.ExistingAttendanceId != target.AttendanceId
					|| row.AttendanceLastModifiedAt != target.LastModifiedAt
					|| row.CaptureMode != policies.AttendancePolicy.CaptureMode)
					throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
				// A file with new punches is still accepted. Replacing a saved mark is a manual correction.
				if (target.Attendance is not null && !policies.AttendancePolicy.ManualCorrectionAllowed)
					AttendanceManualCorrection.EnsureAllowed(policies.AttendancePolicy, true, row.EmployeeId, row.AttendanceDate);
				var key = (row.EmployeeId, row.AttendanceDate);
				try
				{
					var facts = await punchClassifier.ResolveAsync(row.EmployeeId, row.AttendanceDate, target.Attendance,
						approved[row.EmployeeId].ToList(), row.CaptureMode,
						row.PunchFacts is null ? row.StatusType : row.RequestedStatus,
						AttendanceImportPreviewRowEnricher.FilePunch(row.TimeIn), AttendanceImportPreviewRowEnricher.FilePunch(row.TimeOut),
						context[row.EmployeeId], day.Zone);
					if (row.PunchFacts != facts)
						throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
					if (row.ReviewBasis != await punchClassifier.ReviewBasisAsync(day, policies, row.EmployeeId, row.AttendanceDate, facts,
						row.CaptureMode, context[row.EmployeeId]))
						throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
					if (row.PunchFacts is not null && facts.HalfDayStatus is null && row.CaptureMode != AttendanceCaptureMode.ManualStatus)
					{
						var rerun = await workedTimeEvaluator.EvaluateEntryAsync((policies, day.Shifts, day.History),
							employee, row.AttendanceDate,
							row.TimeIn, row.TimeOut,
							row.RequestedStatus, context[row.EmployeeId], schoolLocalArrival: facts.In.SchoolClock,
							schoolLocalDeparture: facts.Out.SchoolClock,
							canonicalElapsed: facts.Out.UtcInstant - facts.In.UtcInstant);
						if (rerun.Status != row.StatusType) throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
					}
					verified.Add(key, (employee, facts));
					context[row.EmployeeId].Add(AttendancePolicyEvaluationPunchContext.From(row.AttendanceDate, facts));
				}
				catch (BusinessException error) when (error.Code is not HRErrorCodes.AttendanceTimeZoneUnavailable and not HRErrorCodes.AttendanceTimeZoneConflict
					and not HRErrorCodes.AttendanceImportPreviewStale)
				{
					throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
				}
			}
		}

		return verified;
	}
}
