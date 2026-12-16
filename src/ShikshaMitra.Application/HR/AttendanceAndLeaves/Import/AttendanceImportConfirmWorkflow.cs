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
	AttendancePayrollWriteGuard payrollWriteGuard)
	: ApplicationService
{
	public async Task<AttendanceImportConfirmResponseDto> ConfirmAsync(AttendanceImportConfirmRequestDto input)
	{
		// Keep all confirmation reads tenant-filtered even inside a broader background unit of work.
		using var tenantFilter = DataFilter.Enable<IMultiTenant>();
		var userId = CurrentUser.Id
			?? throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);

		var cacheKey = AttendanceImportPreviewCacheItem.GetKey(CurrentTenant.Id, input.PreviewToken);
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

		var existingById = await LoadReplacementRowsAsync(cached.Rows);

		var createdCount = 0;
		var replacedCount = 0;
		foreach (var row in cached.Rows)
		{
			var stageId = targets[(row.EmployeeId, row.AttendanceDate)].StageId;
			if (row.ExistingAttendanceId is Guid existingId)
			{
				var existing = existingById[existingId];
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

	private async Task<Dictionary<Guid, EmployeeAttendance>> LoadReplacementRowsAsync(
		IEnumerable<AttendanceImportPreviewCacheRow> rows)
	{
		var ids = rows
			.Where(row => row.ExistingAttendanceId.HasValue)
			.Select(row => row.ExistingAttendanceId.GetValueOrDefault())
			.Distinct()
			.ToArray();
		if (ids.Length == 0)
			return [];

		var query = await employeeAttendanceRepository.GetQueryableAsync();
		var existing = await AsyncExecuter.ToListAsync(query.Where(row => Enumerable.Contains(ids, row.Id)));
		if (existing.Count != ids.Length)
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewStale);

		return existing.ToDictionary(row => row.Id);
	}
}
