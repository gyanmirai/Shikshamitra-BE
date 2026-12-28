using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class LeaveBalanceUnitService(
	IEmployeeLeaveRepository employeeLeaveRepository,
	LeaveWorkCalendarUnitService leaveWorkCalendarUnitService) : DomainService
{
	private ILookup<Guid, LeaveBalanceUnitRow>? batchRows;
	public IDisposable BeginCalendarReadBatch(IEnumerable<Employee> employees) =>
		leaveWorkCalendarUnitService.BeginReadBatch(employees);

	public async Task<IDisposable> BeginReadBatchAsync(
		IReadOnlyCollection<Guid> employeeIds,
		Guid academicYearId)
	{
		var ids = employeeIds.ToArray();
		var query = (await employeeLeaveRepository.GetQueryableAsync()).Where(x =>
			Enumerable.Contains(ids, x.EmployeeId) &&
			x.LeavePolicy != null && x.LeavePolicy.AcademicYearId == academicYearId &&
			(x.Status == EmployeeLeaveStatusType.Approved ||
			 x.Status == EmployeeLeaveStatusType.Pending ||
			 x.Status == EmployeeLeaveStatusType.Reviewed));
		if (await AsyncExecuter.CountAsync(query) > 500000)
		{
			throw new Volo.Abp.BusinessException(HRErrorCodes.ReportPopulationTooLarge);
		}
		var previous = batchRows;
		batchRows = (await AsyncExecuter.ToListAsync(query.Select(x => new LeaveBalanceUnitRow(
			x.EmployeeId, x.ApprovedPaidType ?? x.PaidType, x.Status, x.ApprovedLeaveUnits,
			x.StartDate, x.EndDate, x.HalfDay, academicYearId, x.PendingCreditUnits))))
			.ToLookup(x => x.EmployeeId);
		return new Volo.Abp.DisposeAction(() => batchRows = previous);
	}
	public async Task<decimal> GetApprovedUsedByYearAndPaidTypeAsync(
		Guid employeeId,
		Guid academicYearId,
		LeavePaidType paidType,
		CancellationToken cancellationToken = default)
	{
		var rows = batchRows?[employeeId].Where(x => x.AcademicYearId == academicYearId && x.PaidType == paidType).ToList() ?? await employeeLeaveRepository.GetAnnualBalanceRowsAsync(
			employeeId,
			academicYearId,
			[paidType],
			cancellationToken);

		return SumApprovedUnits(rows);
	}

	public async Task<IReadOnlyDictionary<LeavePaidType, LeavePaidTypeBalanceUnits>> GetBalanceUnitsByYearAndPaidTypeAsync(
		Guid employeeId,
		Guid academicYearId,
		IReadOnlyCollection<LeavePaidType> paidTypes,
		CancellationToken cancellationToken = default)
	{
		if (paidTypes.Count == 0)
		{
			return new Dictionary<LeavePaidType, LeavePaidTypeBalanceUnits>();
		}

		var rows = batchRows?[employeeId].Where(x => x.AcademicYearId == academicYearId && paidTypes.Contains(x.PaidType)).ToList() ?? await employeeLeaveRepository.GetAnnualBalanceRowsAsync(
			employeeId,
			academicYearId,
			paidTypes,
			cancellationToken);
		var pendingCache = new Dictionary<LeaveUnitCacheKey, decimal>();
		var result = new Dictionary<LeavePaidType, LeavePaidTypeBalanceUnits>();

		foreach (var group in rows.GroupBy(x => x.PaidType))
		{
			result[group.Key] = new LeavePaidTypeBalanceUnits(
				group.Key,
				SumApprovedUnits(group),
				await SumPendingUnitsAsync(group, pendingCache, cancellationToken),
				group.Sum(x => x.PendingCreditUnits));
		}

		return result;
	}

	private static decimal SumApprovedUnits(IEnumerable<LeaveBalanceUnitRow> rows) =>
		rows
			.Where(x => x.Status == EmployeeLeaveStatusType.Approved)
			.Sum(x => x.ApprovedLeaveUnits);

	private async Task<decimal> SumPendingUnitsAsync(
		IEnumerable<LeaveBalanceUnitRow> rows,
		Dictionary<LeaveUnitCacheKey, decimal> cache,
		CancellationToken cancellationToken)
	{
		var total = 0m;
		foreach (var row in rows.Where(x => x.Status is EmployeeLeaveStatusType.Pending or EmployeeLeaveStatusType.Reviewed))
		{
			total += await CalculateRequestedUnitsAsync(row, cache, cancellationToken);
		}

		return total;
	}

	private async Task<decimal> CalculateRequestedUnitsAsync(
		LeaveBalanceUnitRow row,
		Dictionary<LeaveUnitCacheKey, decimal> cache,
		CancellationToken cancellationToken)
	{
		var key = new LeaveUnitCacheKey(
			row.EmployeeId,
			row.StartDate.Date,
			row.EndDate.Date,
			row.HalfDay,
			row.AcademicYearId);
		if (cache.TryGetValue(key, out var units))
		{
			return units;
		}

		units = await leaveWorkCalendarUnitService.CalculateUnitsAsync(
			row.EmployeeId,
			row.StartDate.DateTime,
			row.EndDate.DateTime,
			row.HalfDay,
			row.AcademicYearId,
			cancellationToken);
		cache[key] = units;
		return units;
	}

	private sealed record LeaveUnitCacheKey(
		Guid EmployeeId,
		DateTime StartDate,
		DateTime EndDate,
		bool HalfDay,
		Guid? AcademicYearId);
}
