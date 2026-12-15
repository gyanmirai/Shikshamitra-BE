using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class EfCoreEmployeeLeaveRepository
{
	public async Task<List<LeaveBalanceUnitRow>> GetLeaveBalanceRowsByRuleAsync(
		Guid employeeId,
		IReadOnlyCollection<Guid> leavePolicyRuleIds,
		CancellationToken cancellationToken = default)
	{
		if (leavePolicyRuleIds.Count == 0)
		{
			return new List<LeaveBalanceUnitRow>();
		}

		var ruleIds = leavePolicyRuleIds.ToList();
		var dbSet = await GetDbSetAsync();
		return await dbSet
			.IgnoreAutoIncludes()
			.AsNoTracking()
			.Where(x =>
				x.EmployeeId == employeeId &&
				ruleIds.Contains(x.LeavePolicyRuleId) &&
				!x.IsDeleted &&
				(x.Status == EmployeeLeaveStatusType.Approved ||
				 x.Status == EmployeeLeaveStatusType.Pending))
			.Select(x => new LeaveBalanceUnitRow(
				x.EmployeeId,
				x.LeavePolicyId,
				x.LeavePolicyRuleId,
				x.PaidType,
				x.Status,
				x.ApprovedLeaveUnits,
				x.StartDate,
				x.EndDate,
				x.HalfDay,
				x.LeavePolicy != null ? x.LeavePolicy.AcademicYearId : (Guid?)null))
			.ToListAsync(cancellationToken);
	}

	public async Task<List<LeaveBalanceUnitRow>> GetLeaveBalanceRowsByPolicyAndPaidTypeAsync(
		Guid employeeId,
		Guid leavePolicyId,
		IReadOnlyCollection<LeavePaidType> paidTypes,
		CancellationToken cancellationToken = default)
	{
		if (paidTypes.Count == 0)
		{
			return new List<LeaveBalanceUnitRow>();
		}

		var typeIds = paidTypes.ToList();
		var dbSet = await GetDbSetAsync();
		return await dbSet
			.IgnoreAutoIncludes()
			.AsNoTracking()
			.Where(x =>
				x.EmployeeId == employeeId &&
				x.LeavePolicyId == leavePolicyId &&
				typeIds.Contains(x.PaidType) &&
				!x.IsDeleted &&
				(x.Status == EmployeeLeaveStatusType.Approved ||
				 x.Status == EmployeeLeaveStatusType.Pending))
			.Select(x => new LeaveBalanceUnitRow(
				x.EmployeeId,
				x.LeavePolicyId,
				x.LeavePolicyRuleId,
				x.PaidType,
				x.Status,
				x.ApprovedLeaveUnits,
				x.StartDate,
				x.EndDate,
				x.HalfDay,
				x.LeavePolicy != null ? x.LeavePolicy.AcademicYearId : (Guid?)null))
			.ToListAsync(cancellationToken);
	}

	public async Task<IReadOnlySet<Guid>> GetReferencedRuleIdsAsync(
		IReadOnlyCollection<Guid> leavePolicyRuleIds,
		CancellationToken cancellationToken = default)
	{
		if (leavePolicyRuleIds.Count == 0)
		{
			return new HashSet<Guid>();
		}

		var ruleIds = leavePolicyRuleIds.ToList();
		// Deleted audited records still pin immutable rule identities. Keep tenant filtering enabled.
		using var history = historyFilter.Disable<ISoftDelete>();
		var dbSet = await GetDbSetAsync();
		var referenced = await dbSet
			.IgnoreAutoIncludes()
			.AsNoTracking()
			.Where(x => Enumerable.Contains(ruleIds, x.LeavePolicyRuleId))
			.Select(x => x.LeavePolicyRuleId)
			.Distinct()
			.ToListAsync(cancellationToken);
		// Settlements pin both ends of a transfer, including rules without requests.
		var db = await GetDbContextAsync();
		var settlements = await db.Set<ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements.LeaveYearEndSettlementItem>()
			.AsNoTracking()
			.Where(x => Enumerable.Contains(ruleIds, x.SourceLeavePolicyRuleId) ||
				(x.TargetLeavePolicyRuleId.HasValue && Enumerable.Contains(ruleIds, x.TargetLeavePolicyRuleId.Value)))
			.Select(x => new { x.SourceLeavePolicyRuleId, x.TargetLeavePolicyRuleId })
			.ToListAsync(cancellationToken);
		referenced.AddRange(settlements.Select(x => x.SourceLeavePolicyRuleId).Where(ruleIds.Contains));
		referenced.AddRange(settlements.Where(x => x.TargetLeavePolicyRuleId.HasValue)
			.Select(x => x.TargetLeavePolicyRuleId!.Value).Where(ruleIds.Contains));
		return referenced.ToHashSet();
	}
}
