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
	public async Task<List<LeaveBalanceUnitRow>> GetAnnualBalanceRowsAsync(
		Guid employeeId,
		Guid academicYearId,
		IReadOnlyCollection<LeavePaidType> paidTypes,
		CancellationToken cancellationToken = default)
	{
		if (paidTypes.Count == 0)
		{
			return new List<LeaveBalanceUnitRow>();
		}

		var typeIds = paidTypes.ToArray();
		var dbSet = await GetDbSetAsync();
		return await dbSet
			.IgnoreAutoIncludes()
			.AsNoTracking()
			.Where(x =>
				x.EmployeeId == employeeId &&
				x.LeavePolicy != null && x.LeavePolicy.AcademicYearId == academicYearId &&
				Enumerable.Contains(typeIds, x.ApprovedPaidType ?? x.PaidType) &&
				!x.IsDeleted &&
				(x.Status == EmployeeLeaveStatusType.Approved ||
				 x.Status == EmployeeLeaveStatusType.Pending ||
				 x.Status == EmployeeLeaveStatusType.Reviewed))
			.Select(x => new LeaveBalanceUnitRow(
				x.EmployeeId,
				x.ApprovedPaidType ?? x.PaidType,
				x.Status,
				x.ApprovedLeaveUnits,
				x.StartDate,
				x.EndDate,
				x.HalfDay,
				academicYearId,
				x.PendingCreditUnits))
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
		using var history = historyFilter.Disable<ISoftDelete>();
		var dbSet = await GetDbSetAsync();
		var referenced = await dbSet
			.IgnoreAutoIncludes()
			.AsNoTracking()
			.Where(x => Enumerable.Contains(ruleIds, x.LeavePolicyRuleId))
			.Select(x => x.LeavePolicyRuleId)
			.Distinct()
			.ToListAsync(cancellationToken);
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
