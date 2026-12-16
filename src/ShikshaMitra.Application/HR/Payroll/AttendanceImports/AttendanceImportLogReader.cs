using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

[RemoteService(false)]
public class AttendanceImportLogReader(
	IRepository<AttendanceImportBatch, Guid> attendanceImportBatchRepository,
	ISalarySlipRepository salarySlipRepository,
	AttendanceImportEmployeeResolver employeeResolver,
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
		return new PagedResultDto<AttendanceImportLogListItemDto>(
			totalCount,
			items.Select(x => AttendanceImportLogProjection.ToListItemDto(x, finalizedMonthLookup)).ToList());
	}

	public async Task<AttendanceImportLogDetailDto> GetAsync(Guid importId)
	{
		var entity = await access.GetVisibleBatchAsync(importId);

		var finalizedMonthLookup = await BuildFinalizedMonthLookupAsync([entity]);
		return AttendanceImportLogProjection.ToDetailDto(entity, finalizedMonthLookup);
	}

	public async Task<PagedResultDto<AttendanceImportRowDto>> GetRowsAsync(Guid importId, GetAttendanceImportRowsInput input)
	{
		AttendanceImportLogPaging.Validate(input.SkipCount, input.MaxResultCount, maxUpperBound: 500);

		_ = await attendanceImportBatchRepository.FindAsync(importId)
			?? throw new EntityNotFoundException(typeof(AttendanceImportBatch), importId);

		var query = await access.GetVisibleRowsAsync(importId);
		var totalCount = await AsyncExecuter.CountAsync(query);
		var skipCount = Math.Max(0, input.SkipCount);
		var maxResultCount = input.MaxResultCount <= 0 ? 50 : input.MaxResultCount;
		var items = await AsyncExecuter.ToListAsync(
			query
				.OrderBy(x => x.RowNumber)
				.ThenBy(x => x.Id)
				.Skip(skipCount)
				.Take(maxResultCount));
		var employeeLookup = await employeeResolver.BuildLookupByCodeAsync(items);

		return new PagedResultDto<AttendanceImportRowDto>(
			totalCount,
			items.Select(row => AttendanceImportLogProjection.ToRowDto(row, employeeLookup)).ToList());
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

		var slips = await salarySlipRepository.GetQueryableAsync();
		var locked = await AsyncExecuter.ToListAsync(slips
			.Where(slip => Enumerable.Contains(months, slip.MonthYear) &&
				(slip.Status == SalarySlipStatus.Finalized || slip.Status == SalarySlipStatus.Paid))
			.Select(slip => slip.MonthYear)
			.Distinct());
		return locked.ToHashSet(StringComparer.OrdinalIgnoreCase);
	}
}
