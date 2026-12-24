using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public readonly record struct AnnualPaidSettlement(decimal CarryIn, bool IsClosed);

public class LeaveCarryForwardBalanceReader(
	IRepository<LeaveYearEndSettlementItem, Guid> settlementItemRepository,
	IAsyncQueryableExecuter asyncExecuter) : ITransientDependency
{
	private IReadOnlyDictionary<Guid, AnnualPaidSettlement>? batchRows;
	private Guid? batchAcademicYearId;

	public async Task<IDisposable> BeginReadBatchAsync(IReadOnlyCollection<Guid> employeeIds, Guid academicYearId)
	{
		var previous = batchRows;
		var previousYear = batchAcademicYearId;
		batchRows = await ReadAsync(employeeIds.ToArray(), academicYearId, default);
		batchAcademicYearId = academicYearId;
		return new Volo.Abp.DisposeAction(() =>
		{
			batchRows = previous;
			batchAcademicYearId = previousYear;
		});
	}

	public async Task<AnnualPaidSettlement> GetPaidSettlementAsync(
		Guid employeeId,
		Guid academicYearId,
		CancellationToken cancellationToken = default)
	{
		var rows = batchAcademicYearId == academicYearId && batchRows is not null
			? batchRows
			: await ReadAsync([employeeId], academicYearId, cancellationToken);
		return rows.GetValueOrDefault(employeeId);
	}

	private async Task<IReadOnlyDictionary<Guid, AnnualPaidSettlement>> ReadAsync(
		Guid[] ids, Guid academicYearId, CancellationToken cancellationToken)
	{
		// A policy change must neither reset a closed year nor drop a prior year's carry.
		// Only paid leave participates in year-end settlement. Rule IDs remain audit evidence.
		var query = await settlementItemRepository.GetQueryableAsync();
		var items = await asyncExecuter.ToListAsync(query.Where(x =>
			Enumerable.Contains(ids, x.EmployeeId) &&
			x.Status == LeaveYearEndSettlementItemStatus.Finalized &&
			(x.SourceAcademicYearId == academicYearId ||
			 (x.TargetAcademicYearId == academicYearId && x.CarriedDays > 0m)))
			.Select(x => new { x.EmployeeId, x.SourceAcademicYearId, x.TargetAcademicYearId, x.CarriedDays }),
			cancellationToken);

		return items.GroupBy(x => x.EmployeeId).ToDictionary(group => group.Key,
			group => new AnnualPaidSettlement(
				group.Where(x => x.TargetAcademicYearId == academicYearId).Sum(x => x.CarriedDays),
				group.Any(x => x.SourceAcademicYearId == academicYearId)));
	}
}
