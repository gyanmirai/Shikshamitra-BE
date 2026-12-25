using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Puts a settlement into the payroll month that pays it, and takes it out again. Callers hold the school payroll lock.</summary>
public class FinalSettlementPoster(
	IRepository<EmployeeFinalSettlement, Guid> settlements,
	IRepository<PayrollAdjustment, Guid> adjustments,
	IRepository<PayrollRunItemSnapshot, Guid> snapshots,
	ISalarySlipRepository slips,
	IEmployeeRepository employees,
	PayrollAdjustmentWorkflow posting,
	PayrollSnapshotRefresher refresher,
	PayrollIneligibleRowCleaner cleaner,
	HrAuditWriter audit,
	IAsyncQueryableExecuter queries,
	IGuidGenerator guids,
	IClock clock) : ITransientDependency
{
	private const int MonthsAhead = 12;

	internal async Task<(EmployeeFinalSettlement? Open, List<EmployeeFinalSettlement> Locked)> ReadAsync(Guid employeeId)
	{
		var rows = await queries.ToListAsync((await settlements.GetQueryableAsync())
			.Where(x => x.EmployeeId == employeeId && !x.IsWithdrawn).OrderByDescending(x => x.PayMonth));
		var closed = rows.Count == 0 ? [] : await ReadClosedMonthsAsync(employeeId);
		return (rows.FirstOrDefault(x => !closed.Contains(x.PayMonth)), rows.Where(x => closed.Contains(x.PayMonth)).ToList());
	}

	/// <summary>The exit month while it is open, otherwise the first recent or later month the school has not started to lock.</summary>
	internal async Task<string?> FindPayMonthAsync(Guid employeeId, DateOnly lastDay)
	{
		var closed = await ReadClosedMonthsAsync(employeeId);
		var exitMonth = new DateOnly(lastDay.Year, lastDay.Month, 1);
		if (!closed.Contains(Key(exitMonth))) return Key(exitMonth);

		var today = clock.Now;
		var previous = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
		var first = previous > exitMonth ? previous : exitMonth.AddMonths(1);
		var from = Key(first);
		closed.UnionWith(await queries.ToListAsync((await snapshots.GetQueryableAsync())
			.Where(x => x.IsLocked && string.Compare(x.MonthYear, from) >= 0).Select(x => x.MonthYear).Distinct()));
		return Enumerable.Range(0, MonthsAhead).Select(offset => Key(first.AddMonths(offset))).FirstOrDefault(x => !closed.Contains(x));
	}

	internal async Task PostAsync(Employee employee, EmployeeFinalSettlement settlement)
	{
		var (year, month, payMonth) = PayrollRunRules.ParseMonth(settlement.PayMonth);
		await RemovePostingsAsync(employee.Id, payMonth);
		foreach (var line in settlement.GetPostings())
			await posting.UpsertSystemGeneratedAsync(payMonth, employee.Id, line.Name, line.Amount, line.IsEarning, line.Reason,
				null, PayrollAdjustmentSourceTypes.FinalSettlement, guids.Create(), line.EarningComponentId);
		await refresher.RefreshForEmployeeIdsAsync(payMonth, year, month, null, [employee.Id],
			preserveReviewedSnapshots: false, enforceUserScope: false);
	}

	internal async Task WithdrawAsync(Employee employee, EmployeeFinalSettlement settlement, string reason, bool refresh)
	{
		var (year, month, payMonth) = PayrollRunRules.ParseMonth(settlement.PayMonth);
		settlement.Withdraw();
		await settlements.UpdateAsync(settlement, autoSave: true);
		await RemovePostingsAsync(employee.Id, payMonth);
		if (employee.FinalPayMonth == new DateOnly(year, month, 1))
		{
			employee.SetFinalPayMonth(null);
			await employees.UpdateAsync(employee, autoSave: true);
			await cleaner.CleanupAsync(payMonth, [employee], []);
		}
		else if (refresh)
		{
			await refresher.RefreshForEmployeeIdsAsync(payMonth, year, month, null, [employee.Id],
				preserveReviewedSnapshots: false, enforceUserScope: false);
		}
		await RecordAsync(settlement, "withdraw", "Withdrew a final settlement before its payroll was locked.", reason);
	}

	/// <summary>A changed or undone exit makes an open settlement wrong. One in a locked payroll stays as paid.</summary>
	internal async Task WithdrawAfterExitChangeAsync(Employee employee)
	{
		var (open, _) = await ReadAsync(employee.Id);
		if (open != null) await WithdrawAsync(employee, open, "The exit was corrected.", refresh: false);
	}

	internal Task RecordAsync(EmployeeFinalSettlement settlement, string action, string summary, string? reason = null) =>
		audit.WriteAsync(settlement.AcademicYearId, "final_settlement", settlement.Id, settlement.PayMonth, action, summary, reason,
			context: new { settlement.EmployeeId, settlement.LastDay, settlement.LeaveDays, settlement.Notice, settlement.NoticeDays });

	private async Task RemovePostingsAsync(Guid employeeId, string payMonth) =>
		await adjustments.DeleteAsync(x => x.EmployeeId == employeeId && x.MonthYear == payMonth &&
			x.SourceType == PayrollAdjustmentSourceTypes.FinalSettlement, autoSave: true);

	private async Task<HashSet<string>> ReadClosedMonthsAsync(Guid employeeId)
	{
		var locked = await queries.ToListAsync((await snapshots.GetQueryableAsync())
			.Where(x => x.EmployeeId == employeeId && x.IsLocked).Select(x => x.MonthYear));
		var issued = await queries.ToListAsync((await slips.GetQueryableAsync()).Where(x => x.EmployeeId == employeeId &&
			(x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid)).Select(x => x.MonthYear));
		return locked.Concat(issued).ToHashSet();
	}

	private static string Key(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}
