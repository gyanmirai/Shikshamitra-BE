using ShikshaMitra.HR.Payroll.RunPayroll;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Policies;

internal sealed record AssignmentCoverage(HashSet<Guid> Staff, DateTime From, DateTime? To, AffectedEmployeePreview? Members = null);

public class HrPolicyPayrollRiskReader(
	IRepository<PayrollRunItemSnapshot, Guid> payrollSnapshotRepository,
	IAsyncQueryableExecuter asyncExecuter) : ITransientDependency
{
	internal async Task FillPayrollRiskAsync(HrPolicyImpactPreviewDto preview, HrEffectiveImpact impact,
		WorkCalendarPolicyReferences calendars, List<string>? changedMonths)
	{
		if (!impact.ChangesRules && impact.ReplacedId == null) return;
		var query = await payrollSnapshotRepository.GetQueryableAsync();
		var changed = impact.ChangesRules ? preview.PolicyId : null;
		var displaced = impact.ReplacedId;
		var attendance = calendars.AttendancePolicyIds.ToList();
		var payroll = calendars.PayrollPolicyIds.ToList();
		query = preview.PolicyType switch
		{
			"payroll" => query.Where(x => x.PayrollPolicyId != null &&
				(x.PayrollPolicyId == changed || x.PayrollPolicyId == displaced)),
			"attendance" => query.Where(x => x.AttendancePolicyId != null &&
				(x.AttendancePolicyId == changed || x.AttendancePolicyId == displaced)),
			_ => query.Where(x => (x.WorkCalendarPolicyId != null && x.WorkCalendarPolicyId == changed) ||
				(x.AttendancePolicyId.HasValue && attendance.Contains(x.AttendancePolicyId.Value)) ||
				(x.PayrollPolicyId.HasValue && payroll.Contains(x.PayrollPolicyId.Value)))
		};
		if (changedMonths != null)
			query = query.Where(x => changedMonths.Contains(x.MonthYear));
		var snapshots = await asyncExecuter.ToListAsync(query.Select(x => new
		{
			x.EmployeeId, x.MonthYear, x.IsLocked, x.PayrollPolicyId, x.AttendancePolicyId
		}));
		var inherited = impact.Windows.Where(x => x.Winner == null).ToLookup(x => x.EmployeeId);
		var affected = snapshots.Where(x => !displaced.HasValue ||
			(preview.PolicyType == "payroll" ? x.PayrollPolicyId : x.AttendancePolicyId) != displaced ||
			inherited[x.EmployeeId].Any(window => MonthOverlapsAssignment(x.MonthYear, window.From, window.To))).ToList();

		preview.AffectedPayrollMonths = affected
			.GroupBy(x => x.MonthYear)
			.Select(x => BuildPeriod(x.Key, x.Count(), "snapshot"))
			.OrderBy(x => x.Year)
			.ThenBy(x => x.Month)
			.ThenBy(x => x.Label, StringComparer.Ordinal)
			.ToList();
		preview.LockedPayrollMonths = affected
			.Where(x => x.IsLocked)
			.GroupBy(x => x.MonthYear)
			.Select(x => BuildPeriod(x.Key, x.Count(), "locked"))
			.OrderBy(x => x.Year)
			.ThenBy(x => x.Month)
			.ThenBy(x => x.Label, StringComparer.Ordinal)
			.ToList();
		preview.HasStalePayrollRisk = preview.LockedPayrollMonths.Count > 0;
	}

	public async Task FillEmployeeAssignmentPayrollRiskAsync(
		HrPolicyImpactPreviewDto preview,
		Guid employeeId,
		DateTime effectiveFrom,
		DateTime? effectiveTo)
	{
		await FillAssignmentPayrollRiskAsync(preview, [employeeId], effectiveFrom, effectiveTo);
	}

	public Task FillAssignmentPayrollRiskAsync(
		HrPolicyImpactPreviewDto preview,
		IReadOnlyCollection<Guid> employeeIds,
		DateTime effectiveFrom,
		DateTime? effectiveTo) =>
		FillCoverageRiskAsync(preview, [new(employeeIds.ToHashSet(), effectiveFrom, effectiveTo)]);

	internal async Task FillCoverageRiskAsync(HrPolicyImpactPreviewDto preview, List<AssignmentCoverage> periods)
	{
		var employeeIds = periods.SelectMany(x => x.Staff).Distinct().ToList();
		if (employeeIds.Count == 0) return;
		var query = await payrollSnapshotRepository.GetQueryableAsync();
		var snapshots = await asyncExecuter.ToListAsync(query.Where(x => employeeIds.Contains(x.EmployeeId))
			.Select(x => new { x.EmployeeId, x.MonthYear, x.IsLocked }));
		var affected = snapshots
			.Where(x => periods.Any(p => p.Staff.Contains(x.EmployeeId) && MonthOverlapsAssignment(x.MonthYear, p.From, p.To, p.Members, x.EmployeeId)))
			.ToList();

		preview.AffectedPayrollMonths = affected
			.GroupBy(x => x.MonthYear)
			.Select(x => BuildPeriod(x.Key, x.Count(), "snapshot"))
			.OrderBy(x => x.Year)
			.ThenBy(x => x.Month)
			.ThenBy(x => x.Label, StringComparer.Ordinal)
			.Take(12)
			.ToList();
		preview.LockedPayrollMonths = affected
			.Where(x => x.IsLocked)
			.GroupBy(x => x.MonthYear)
			.Select(x => BuildPeriod(x.Key, x.Count(), "locked"))
			.OrderBy(x => x.Year)
			.ThenBy(x => x.Month)
			.ThenBy(x => x.Label, StringComparer.Ordinal)
			.Take(12)
			.ToList();
		preview.HasStalePayrollRisk = preview.LockedPayrollMonths.Count > 0;
	}

	private static HrPolicyAffectedPeriodDto BuildPeriod(string monthYear, int count, string status)
	{
		var (year, month) = ParseMonthYear(monthYear);
		return new HrPolicyAffectedPeriodDto
		{
			Year = year,
			Month = month,
			Label = monthYear,
			Count = count,
			Status = status
		};
	}

	private static (int Year, int Month) ParseMonthYear(string monthYear)
	{
		if (monthYear.Length >= 7 &&
		    int.TryParse(monthYear[..4], out var year) &&
		    int.TryParse(monthYear.Substring(5, 2), out var month))
		{
			return (year, month);
		}

		return (0, 0);
	}

	private static bool MonthOverlapsAssignment(
		string monthYear,
		DateTime effectiveFrom,
		DateTime? effectiveTo,
		AffectedEmployeePreview? members = null,
		Guid employeeId = default)
	{
		var (year, month) = ParseMonthYear(monthYear);
		if (year <= 0 || month <= 0)
		{
			return false;
		}

		var monthStart = new DateTime(year, month, 1);
		var monthEnd = monthStart.AddMonths(1).AddDays(-1);
		var assignmentEnd = effectiveTo?.Date ?? DateTime.MaxValue.Date;
		if (effectiveFrom.Date > monthEnd || assignmentEnd < monthStart) return false;
		if (members == null || !members.Memberships.TryGetValue(employeeId, out var history)) return true;
		return history.Includes(members.TargetKey, effectiveFrom.Date > monthStart ? effectiveFrom : monthStart,
				assignmentEnd < monthEnd ? assignmentEnd : monthEnd);
	}
}
