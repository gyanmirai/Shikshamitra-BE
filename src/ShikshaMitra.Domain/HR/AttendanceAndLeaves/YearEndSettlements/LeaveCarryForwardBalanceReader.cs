using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public class LeaveCarryForwardBalanceReader(
	IRepository<LeaveYearEndSettlementItem, Guid> settlementItemRepository,
	IAsyncQueryableExecuter asyncExecuter) : ITransientDependency
{
	private ILookup<Guid, LeaveYearEndSettlementItem>? batchRows;
	private Guid? batchAcademicYearId;

	public async Task<IDisposable> BeginReadBatchAsync(IReadOnlyCollection<Guid> employeeIds, Guid academicYearId)
	{
		var ids = employeeIds.ToArray();
		var previous = batchRows;
		var previousYear = batchAcademicYearId;
		var query = await settlementItemRepository.GetQueryableAsync();
		batchRows = (await asyncExecuter.ToListAsync(query.Where(x =>
			Enumerable.Contains(ids, x.EmployeeId) &&
			x.TargetAcademicYearId == academicYearId &&
			x.Status == LeaveYearEndSettlementItemStatus.Finalized &&
			x.CarriedDays > 0m))).ToLookup(x => x.EmployeeId);
		batchAcademicYearId = academicYearId;
		return new Volo.Abp.DisposeAction(() =>
		{
			batchRows = previous;
			batchAcademicYearId = previousYear;
		});
	}

	public async Task<IReadOnlyDictionary<Guid, decimal>> GetCarryInByRuleAsync(
		Guid employeeId,
		Guid academicYearId,
		IReadOnlyCollection<Guid> leavePolicyRuleIds,
		CancellationToken cancellationToken = default)
	{
		if (leavePolicyRuleIds.Count == 0)
		{
			return new Dictionary<Guid, decimal>();
		}

		var ruleIds = leavePolicyRuleIds.ToList();
		var rows = batchAcademicYearId == academicYearId
			? batchRows?[employeeId].Where(x =>
				x.TargetLeavePolicyRuleId.HasValue && ruleIds.Contains(x.TargetLeavePolicyRuleId.Value)).ToList()
			: null;
		if (rows == null)
		{
			var query = await settlementItemRepository.GetQueryableAsync();
			rows = await asyncExecuter.ToListAsync(query.Where(x =>
				x.EmployeeId == employeeId &&
				x.TargetAcademicYearId == academicYearId &&
				x.TargetLeavePolicyRuleId.HasValue &&
				ruleIds.Contains(x.TargetLeavePolicyRuleId.Value) &&
				x.Status == LeaveYearEndSettlementItemStatus.Finalized &&
				x.CarriedDays > 0m), cancellationToken);
		}

		return rows
			.GroupBy(x => x.TargetLeavePolicyRuleId!.Value)
			.ToDictionary(x => x.Key, x => x.Sum(item => item.CarriedDays));
	}
}