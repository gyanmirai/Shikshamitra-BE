using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

[RemoteService(false)]
public class AttendanceImportRowsSaveWorkflow(
	ISalarySlipRepository salarySlipRepository,
	TakeAttendanceAppService takeAttendanceAppService,
	AttendanceImportEmployeeResolver employeeResolver,
	AttendanceImportLogAccessService accessService)
	: ApplicationService, ITransientDependency
{
	public async Task<AttendanceImportRowsSaveOutput> SaveRowsAsync(Guid importId, AttendanceImportRowsSaveInput input)
	{
		if (input.Entries == null || input.Entries.Count == 0)
			throw new BusinessException(HRErrorCodes.TakeAttendanceEmptyEntries);
		var requested = input.Entries.Select(entry => entry.RowId).Distinct().ToList();
		if (requested.Count != input.Entries.Count)
			throw new BusinessException(HRErrorCodes.AttendanceImportRowMismatch)
				.WithData("reason", "Duplicate import row ids are not allowed.");

		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_MarkAttendance.Add);
		var visibleBatch = (await accessService.GetVisibleBatchAsync(importId)).Batch;
		await ResolveRowsAsync(visibleBatch);
		var batch = await accessService.GetBatchForUpdateAsync(importId, requireWholeBatch: false);
		if (batch.RunSource == AttendanceImportRunSource.FileUpload && batch.Status != AttendanceImportBatchStatus.Confirmed)
			throw new BusinessException(HRErrorCodes.AttendanceImportConfirmationRequired);
		if (batch.IsBatchLocked)
			throw new BusinessException(HRErrorCodes.AttendanceImportBatchLocked);
		if (!string.IsNullOrWhiteSpace(batch.PayrollMonthYear) &&
			await salarySlipRepository.HasFinalizedSlipsForMonthAsync(batch.PayrollMonthYear))
			throw new BusinessException(HRErrorCodes.AttendanceImportPayrollLocked);

		var (entries, _) = await ResolveRowsAsync(batch);
		if (entries.Select(item => (item.Entry.EmployeeId, item.AttendanceDate)).Distinct().Count() != entries.Count)
			throw new BusinessException(HRErrorCodes.AttendanceImportRowMismatch)
				.WithData("reason", "Duplicate staff/date entries are not allowed.");
		var prepared = await takeAttendanceAppService.PrepareImportWritesAsync(
			entries.Select(item => (item.AttendanceDate, item.Entry)).ToList());
		var (verified, rows) = await ResolveRowsAsync(batch);
		if (!entries.Select(item => (item.RowId, item.Entry.EmployeeId, item.AttendanceDate))
			.SequenceEqual(verified.Select(item => (item.RowId, item.Entry.EmployeeId, item.AttendanceDate))))
			throw new BusinessException(HRErrorCodes.AttendanceImportRowMismatch);
		await takeAttendanceAppService.ApplyImportWritesAsync(prepared);
		var updates = prepared.ToDictionary(item => (item.Desired.EmployeeId, item.Desired.AttendanceDate));
		foreach (var entry in entries)
		{
			var update = updates[(entry.Entry.EmployeeId, entry.AttendanceDate)];
			var row = rows[entry.RowId];
			var command = entry.Entry.Entry;
			if (update.MetadataOnly)
			{
				if (command.HasRemarks) row.UpdateLinkedAttendanceRemarks(update.Desired.Remarks);
				continue;
			}

			var attendance = update.Desired;
			row.UpdateEditableValues(
				FormatPunch(attendance.SchoolLocalTimeIn, attendance.TimeIn, command.HasPunchEdit),
				FormatPunch(attendance.SchoolLocalTimeOut, attendance.TimeOut, command.HasPunchEdit),
				attendance.StatusType.ToString(), attendance.Remarks, update.Warnings);
		}
		if (UnitOfWorkManager.Current != null)
			await UnitOfWorkManager.Current.SaveChangesAsync();
		return new AttendanceImportRowsSaveOutput { UpsertedCount = prepared.Count };

		async Task<(List<NormalizedAttendanceImportSaveEntry> Entries, Dictionary<Guid, AttendanceImportRow> Rows)>
			ResolveRowsAsync(AttendanceImportBatch candidate)
		{
			var visible = await accessService.GetVisibleRowsAsync(candidate);
			var matches = await AsyncExecuter.ToListAsync(visible.Where(row => requested.Contains(row.Id)));
			if (matches.Count != requested.Count) throw new BusinessException(HRErrorCodes.AttendanceImportRowMismatch);
			var employees = await employeeResolver.ResolveRowEmployeesAsync(candidate, matches);
			var byId = matches.ToDictionary(row => row.Id);
			var normalized = AttendanceImportSaveEntryNormalizer.Normalize(input.Entries, byId, employees,
				candidate.RunSource == AttendanceImportRunSource.Integration);
			return (normalized, byId);
		}
	}

	private static string? FormatPunch(TimeOnly? schoolClock, DateTimeOffset? legacy, bool explicitEdit) =>
		schoolClock?.ToString("HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture) ??
		legacy?.ToString(explicitEdit ? "HH:mm:ss.FFFFFF" : "HH:mm", CultureInfo.InvariantCulture);
}
