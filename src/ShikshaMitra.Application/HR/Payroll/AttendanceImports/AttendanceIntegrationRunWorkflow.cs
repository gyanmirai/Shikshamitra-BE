using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

[RemoteService(false)]
public class AttendanceIntegrationRunWorkflow(
	IRepository<AttendanceImportBatch, Guid> attendanceImportBatchRepository,
	IRepository<AttendanceImportRow, Guid> attendanceImportRowRepository,
	TakeAttendanceAccessService accessService,
	AttendancePayrollWriteGuard payrollWriteGuard,
	AttendanceIntegrationRunAttendanceWriter attendanceWriter)
	: ApplicationService, ITransientDependency
{
	public Task<AttendanceIntegrationRunResponseDto> RecordIntegrationRunAsync(AttendanceIntegrationRunRequestDto input) =>
		RecordAsync(input, null);

	internal async Task<AttendanceIntegrationRunResponseDto> RecordAsync(
		AttendanceIntegrationRunRequestDto input, AttendanceDeviceDay? device)
	{
		if (!CurrentTenant.Id.HasValue || !await accessService.HasSchoolWideAccessAsync())
		{
			throw new BusinessException(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);
		}

		if (input.Rows == null || input.Rows.Count == 0)
		{
			throw new BusinessException(HRErrorCodes.AttendanceImportNoValidRows);
		}

		var reference = input.ExternalCorrelationId?.Trim();
		if (string.IsNullOrEmpty(reference) || reference.Length > 100 ||
			input.RunSource is not (AttendanceImportRunSource.Integration or AttendanceImportRunSource.Internal))
			throw new BusinessException(HRErrorCodes.AttendanceImportRowMismatch);
		var provider = string.IsNullOrWhiteSpace(input.IntegrationProvider) ? null : input.IntegrationProvider.Trim();
		var parsedRows = input.Rows
			.Select(x => new ParsedIntegrationRow(x, AttendanceIntegrationRunParsing.ParseRowDate(x.AttendanceDate)))
			.ToList();
		var monthYear = ResolvePayrollMonth(parsedRows);
		if (parsedRows.Select(row => (row.Row.EmployeeId, row.AttendanceDate)).Distinct().Count() != parsedRows.Count)
			throw new BusinessException(HRErrorCodes.AttendanceImportRowMismatch)
				.WithData("reason", "Duplicate staff/date rows are not allowed.");
		var fingerprint = PayrollSubmissionEvidence.Fingerprint(new
		{
			input.FileName, input.RunSource,
			Rows = parsedRows.OrderBy(x => x.Row.EmployeeId).ThenBy(x => x.AttendanceDate).Select(x => new
			{
				x.Row.EmployeeId, x.AttendanceDate, x.Row.TimeIn, x.Row.TimeOut, x.Row.Status,
				x.Row.EducationMediumStageId, x.Row.Remarks
			})
		});
		var employees = parsedRows.Select(row => row.Row.EmployeeId).Distinct().ToArray();
		var targets = parsedRows.Select(x => (x.Row.EmployeeId, x.AttendanceDate));
		if (device == null)
		{
			await payrollWriteGuard.EnsureEditableAsync(targets);
			await LazyServiceProvider.LazyGetRequiredService<IEmployeeShiftWriteFence>().LockManyAsync(employees);
			await accessService.EnsureIndependentImportAsync(employees);
		}
		else
		{
			// The device posting transaction already holds the school fence and the employee rows.
			await payrollWriteGuard.EnsureEditableUnderFenceAsync(targets);
			// Recheck the login link from the fresh employee rows loaded after taking the write locks.
			if (CurrentUser.Id is not Guid actor || employees.Any(id =>
				!device.Day.Employees.TryGetValue(id, out var staff) || staff.TenantId != CurrentTenant.Id || staff.UserId == actor))
				throw new BusinessException(HRErrorCodes.AttendanceSelfActionForbidden);
		}

		// The school payroll fence serializes the indexed receipt lookup and insert across API instances.
		var school = CurrentTenant.Id.Value;
		var prior = await attendanceImportBatchRepository.FindAsync(x => x.TenantId == school &&
			x.ExternalCorrelationId == reference && x.IntegrationProvider == provider);
		if (prior != null)
		{
			if (prior.ImportedByUserId != CurrentUser.Id || prior.Status != AttendanceImportBatchStatus.Confirmed ||
				!prior.ExtraProperties.TryGetValue(FingerprintKey, out var stored) || stored as string != fingerprint)
				throw new BusinessException(HRErrorCodes.AttendanceIntegrationConflict);
			return Receipt(prior);
		}

		var batchId = GuidGenerator.Create();
		var batch = CreateBatch(input, batchId, monthYear, reference, provider);
		batch.ExtraProperties[FingerprintKey] = fingerprint;

		var outcome = await attendanceWriter.WriteUnderFenceAsync(parsedRows, batchId, device);
		batch.SetRunTiming(batch.RunStartedAt, Clock.Now);
		batch.MarkConfirmed(input.Rows.Count, outcome.Created, outcome.Replaced, Clock.Now);
		// Device receipts and marks are flushed together when the posting transaction completes.
		await attendanceImportBatchRepository.InsertAsync(batch, autoSave: false);
		await attendanceImportRowRepository.InsertManyAsync(outcome.ImportRows, autoSave: device == null);
		return Receipt(batch);
	}

	private const string FingerprintKey = "AttendanceIntegrationFingerprint";

	private static AttendanceIntegrationRunResponseDto Receipt(AttendanceImportBatch batch) => new()
	{
		BatchId = batch.Id, CreatedCount = batch.CreatedCount, ReplacedCount = batch.ReplacedCount
	};

	private AttendanceImportBatch CreateBatch(AttendanceIntegrationRunRequestDto input, Guid batchId, string monthYear,
		string reference, string? provider)
	{
		var userId = CurrentUser.Id ?? throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);
		var userName = CurrentUser.UserName ?? "system";
		var payrollMonthApi = AttendanceIntegrationRunParsing.ToApiMonthYear(monthYear);
		var payrollMonthStored = string.IsNullOrWhiteSpace(payrollMonthApi)
			? null
			: (payrollMonthApi.Length > 20 ? payrollMonthApi[..20] : payrollMonthApi);

		return new AttendanceImportBatch(
			id: batchId,
			tenantId: CurrentTenant.Id,
			fileName: string.IsNullOrWhiteSpace(input.FileName) ? "integration-run" : input.FileName[..Math.Min(input.FileName.Length, 255)],
			importedByUserId: userId,
			importedByName: userName.Length > 128 ? userName[..128] : userName,
			importedAt: Clock.Now,
			payrollMonthYear: monthYear,
			payrollMonth: payrollMonthStored,
			totalRows: input.Rows.Count,
			validRows: input.Rows.Count,
			invalidRows: 0,
			createCount: 0,
			replaceCount: 0,
			errorsSummary: [],
			warningsSummary: [],
			runSource: input.RunSource,
			externalCorrelationId: reference,
			integrationProvider: provider,
			runStartedAt: Clock.Now,
			runFinishedAt: null,
			isBatchLocked: false);
	}

	private static string ResolvePayrollMonth(List<ParsedIntegrationRow> parsedRows)
	{
		var firstDate = parsedRows[0].AttendanceDate;
		if (parsedRows.Any(x => x.AttendanceDate.Year != firstDate.Year || x.AttendanceDate.Month != firstDate.Month))
		{
			throw new BusinessException(HRErrorCodes.AttendanceImportMultiplePayrollMonths);
		}

		return $"{firstDate:yyyy-MM}";
	}

}
