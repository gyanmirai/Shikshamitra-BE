using Microsoft.Extensions.Caching.Distributed;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Payroll.RunPayroll;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Caching;
using Volo.Abp.Domain.Repositories;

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
	AttendancePayrollWriteGuard payrollWriteGuard)
	: ApplicationService
{
	public async Task<AttendanceImportConfirmResponseDto> ConfirmAsync(AttendanceImportConfirmRequestDto input)
	{
		var userId = CurrentUser.Id
			?? throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);

		var cacheKey = GetPreviewCacheKey(input.PreviewToken);
		var cached = await previewCache.GetAsync(cacheKey);
		if (cached == null)
		{
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewExpired);
		}

		// Preview payloads live in distributed cache, so ABP query filters cannot enforce this ownership boundary.
		if (cached.UserId != userId || cached.TenantId != CurrentTenant.Id)
		{
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);
		}

		if (cached.Rows.Count == 0)
		{
			throw new BusinessException(HRErrorCodes.AttendanceImportNoValidRows);
		}

		var requested = cached.Rows.Select(x => (x.EmployeeId, x.AttendanceDate)).Distinct().ToList();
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
		var targets = await scopeReader.ResolveAsync(scope, requested);
		if (targets.Count != requested.Count)
			throw new BusinessException(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);

		await payrollWriteGuard.EnsureEditableUnderFenceAsync(requested);
		var captureModeLookup = await captureModeLookupResolver.ResolveForPairsAsync(requested);
		foreach (var row in cached.Rows)
		{
			var target = targets[(row.EmployeeId, row.AttendanceDate)];
			var currentAction = target.AttendanceId.HasValue ? "replace" : "create";
			if (!target.IsEligible || row.Action != currentAction || row.ExistingAttendanceId != target.AttendanceId
				|| row.AttendanceLastModifiedAt != target.LastModifiedAt
				|| row.CaptureMode != captureModeLookup.GetValueOrDefault((row.EmployeeId, row.AttendanceDate)))
				throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);
		}

		var employeeIds = cached.Rows.Select(x => x.EmployeeId).Distinct().ToList();
		var minDate = cached.Rows.Min(x => x.AttendanceDate);
		var maxDate = cached.Rows.Max(x => x.AttendanceDate);

		var attendanceQuery = await employeeAttendanceRepository.GetQueryableAsync();

		var existingRows = await AsyncExecuter.ToListAsync(
			attendanceQuery.Where(x =>
				employeeIds.Contains(x.EmployeeId) &&
				x.AttendanceDate >= minDate &&
				x.AttendanceDate <= maxDate));

		var existingLookup = existingRows.ToDictionary(
			x => AttendanceImportPreviewMapper.BuildRowKey(x.EmployeeId, x.AttendanceDate),
			x => x);

		var createdCount = 0;
		var replacedCount = 0;
		foreach (var row in cached.Rows)
		{
			var key = AttendanceImportPreviewMapper.BuildRowKey(row.EmployeeId, row.AttendanceDate);
			var stageId = targets[(row.EmployeeId, row.AttendanceDate)].StageId;
			if (existingLookup.TryGetValue(key, out var existing))
			{
				existing.TimeIn = row.TimeIn;
				existing.TimeOut = row.TimeOut;
				existing.StatusType = row.StatusType;
				existing.Source = AttendanceRecordSource.CsvImport;
				existing.EducationMediumStageId = stageId;
				existing.Remarks = row.Remarks;
				await employeeAttendanceRepository.UpdateAsync(existing, autoSave: false);
				replacedCount++;
				continue;
			}

			await employeeAttendanceRepository.InsertAsync(new EmployeeAttendance
			{
				TenantId = CurrentTenant.Id,
				EmployeeId = row.EmployeeId,
				AttendanceDate = row.AttendanceDate,
				TimeIn = row.TimeIn,
				TimeOut = row.TimeOut,
				StatusType = row.StatusType,
				Source = AttendanceRecordSource.CsvImport,
				EducationMediumStageId = stageId,
				Remarks = row.Remarks
			}, autoSave: false);

			createdCount++;
		}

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

	private string GetPreviewCacheKey(string token) =>
		$"AttendanceImportPreview:Tenant:{CurrentTenant.Id ?? Guid.Empty}:Token:{token}";
}
