using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Import;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Policies;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

[RemoteService(false)]
public class AttendanceImportLogReader(
	Lazy<IRepository<AttendanceImportBatch, Guid>> attendanceImportBatchRepository,
	Lazy<ISalarySlipRepository> salarySlipRepository,
	Lazy<AttendanceImportEmployeeResolver> employeeResolver,
	Lazy<AttendanceImportScopeReader> targetReader,
	Lazy<IEmployeeLeaveRepository> leaves,
	Lazy<AttendanceCaptureModeLookupResolver> captureModes,
	AttendanceImportLogAccessService access)
	: ApplicationService, ITransientDependency
{
	public async Task<PagedResultDto<AttendanceImportLogListItemDto>> GetListAsync(GetAttendanceImportLogListInput input)
	{
		AttendanceImportLogPaging.Validate(input.SkipCount, input.MaxResultCount, maxUpperBound: 200);

		var query = await access.GetVisibleBatchesAsync();

		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim();
			query = query.Where(x =>
				x.Batch.FileName.Contains(search) ||
				x.Batch.ImportedByName.Contains(search));
		}

		if (!string.IsNullOrWhiteSpace(input.PayrollMonth))
		{
			if (!PayrollMonthNormalizer.TryNormalizeToInternal(input.PayrollMonth, out var normalizedPayrollMonth))
			{
				throw new BusinessException(HRErrorCodes.InvalidMonthYearFormat)
					.WithData("providedMonth", input.PayrollMonth)
					.WithData("acceptedFormats", "YYYY-MM, MMMM-YYYY, or date-like values");
			}

			query = query.Where(x => x.Batch.PayrollMonthYear == normalizedPayrollMonth);
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var skipCount = Math.Max(0, input.SkipCount);
		var maxResultCount = input.MaxResultCount <= 0 ? 50 : input.MaxResultCount;
		var items = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(x => x.Batch.ImportedAt)
				.ThenBy(x => x.Batch.Id)
				.Skip(skipCount)
				.Take(maxResultCount));

		var finalizedMonthLookup = await BuildFinalizedMonthLookupAsync(items);
		await access.PopulateScopedIntegrationCountsAsync(items);
		return new PagedResultDto<AttendanceImportLogListItemDto>(
			totalCount,
			items.Select(x => AttendanceImportLogProjection.ToListItemDto(x, finalizedMonthLookup)).ToList());
	}

	public async Task<AttendanceImportLogDetailDto> GetAsync(Guid importId)
	{
		var entity = await access.GetVisibleBatchAsync(importId);

		var finalizedMonthLookup = await BuildFinalizedMonthLookupAsync([entity]);
		await access.PopulateScopedIntegrationCountsAsync([entity]);
		return AttendanceImportLogProjection.ToDetailDto(entity, finalizedMonthLookup);
	}

	public async Task<PagedResultDto<AttendanceImportRowDto>> GetRowsAsync(Guid importId, GetAttendanceImportRowsInput input)
	{
		AttendanceImportLogPaging.Validate(input.SkipCount, input.MaxResultCount, maxUpperBound: 500);

		var batch = await attendanceImportBatchRepository.Value.FindAsync(importId)
			?? throw new EntityNotFoundException(typeof(AttendanceImportBatch), importId);
		if (batch.RunSource == AttendanceImportRunSource.Integration)
			await access.GetVisibleBatchAsync(importId);

		var query = await access.GetVisibleRowsAsync(batch);
		var totalCount = await AsyncExecuter.CountAsync(query);
		var skipCount = Math.Max(0, input.SkipCount);
		var maxResultCount = input.MaxResultCount <= 0 ? 50 : input.MaxResultCount;
		var items = await AsyncExecuter.ToListAsync(
			query
				.OrderBy(x => x.RowNumber)
				.ThenBy(x => x.Id)
				.Skip(skipCount)
				.Take(maxResultCount));
		var employeeLookup = await employeeResolver.Value.ResolveRowEmployeesAsync(batch, items);
		var result = items.Select(row => AttendanceImportLogProjection.ToRowDto(row, employeeLookup[row.Id], batch)).ToList();
		if (batch.Status == AttendanceImportBatchStatus.Confirmed)
		{
			var dated = new Dictionary<Guid, (Guid EmployeeId, DateOnly Date)>();
			foreach (var row in result.Where(row => row.EmployeeId.HasValue))
				if (AttendanceImportSaveEntryParsing.TryParseImportRowDate(row.AttendanceDate, out var date))
					dated[row.Id] = (row.EmployeeId!.Value, date);
			var targets = await targetReader.Value.ResolveAsync(await targetReader.Value.GetScopeAsync(), dated.Values.Distinct().ToList());
			var approved = new HashSet<(Guid EmployeeId, DateOnly Date)>();
			foreach (var group in targets.Keys.GroupBy(key => key.Date))
			{
				var coverage = await leaves.Value.GetApprovedAttendanceLeaveRowsForDateAsync(group.Select(key => key.EmployeeId).ToList(), group.Key);
				foreach (var leave in coverage.Where(leave => leave.HasShiftRelativeEvidence))
					approved.Add((leave.EmployeeId, group.Key));
			}
			var modes = await captureModes.Value.ResolveForDatesOrDefaultAsync(
				targets.Keys.Select(key => key.EmployeeId), targets.Keys.Select(key => key.Date));
			foreach (var row in result)
			{
				if (!dated.TryGetValue(row.Id, out var key) || !targets.TryGetValue(key, out var target))
				{
					row.CanEditAttendance = false;
					continue;
				}
				var attendance = target.Attendance;
				row.CanEditAttendance = row.CanEditAttendance && target.IsEligible;
				row.RequiresExplicitPunchEdit = AttendancePunchEditProtection.HasAcceptedAttendanceEvidence(attendance) || approved.Contains(key);
				row.IsStatusOnly = modes.GetValueOrDefault(key, AttendanceCaptureMode.Integrated) == AttendanceCaptureMode.ManualStatus;
				row.HasSavedAttendance = attendance is not null;
				row.SavedAttendanceStatus = attendance?.StatusType.ToString();
				row.SavedAttendanceTimeIn = attendance?.TimeIn;
				row.SavedAttendanceTimeOut = attendance?.TimeOut;
				row.AcceptedSchoolTimeZoneId = attendance?.AcceptedSchoolTimeZoneId;
				row.SchoolLocalTimeIn = attendance?.SchoolLocalTimeIn?.ToString("HH:mm:ss.FFFFFF", System.Globalization.CultureInfo.InvariantCulture);
				row.SchoolLocalTimeOut = attendance?.SchoolLocalTimeOut?.ToString("HH:mm:ss.FFFFFF", System.Globalization.CultureInfo.InvariantCulture);
			}
		}
		return new PagedResultDto<AttendanceImportRowDto>(totalCount, result);
	}

	private async Task<HashSet<string>> BuildFinalizedMonthLookupAsync(IEnumerable<ScopedImportBatch> items)
	{
		var months = items
			.Where(x => x.Batch.Status == AttendanceImportBatchStatus.Confirmed)
			.Select(x => x.Batch.PayrollMonthYear)
			.Where(month => !string.IsNullOrWhiteSpace(month))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToArray();
		if (months.Length == 0)
			return [];

		var slips = await salarySlipRepository.Value.GetQueryableAsync();
		var locked = await AsyncExecuter.ToListAsync(slips
			.Where(slip => Enumerable.Contains(months, slip.MonthYear) &&
				(slip.Status == SalarySlipStatus.Finalized || slip.Status == SalarySlipStatus.Paid))
			.Select(slip => slip.MonthYear)
			.Distinct());
		return locked.ToHashSet(StringComparer.OrdinalIgnoreCase);
	}
}
