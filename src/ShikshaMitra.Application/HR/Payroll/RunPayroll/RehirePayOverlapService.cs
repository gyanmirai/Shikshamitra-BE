using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Stops a returning staff member being paid twice for days an earlier employment record already covers.</summary>
public class RehirePayOverlapService(
	IEmployeeRepository employees,
	ISalarySlipRepository slips,
	IRepository<PayrollRunItemSnapshot, Guid> snapshots,
	IRepository<PayslipCorrection, Guid> corrections,
	IRepository<PayrollPreviewRun, Guid> runs,
	PayrollSnapshotReviewInvalidator reviews,
	IAsyncQueryableExecuter queries,
	IClock clock) : ITransientDependency
{
	private sealed record Period(Guid Id, Guid? PreviousId, DateOnly? Joining, DateOnly? LastDay);

	internal async Task AddIssuesAsync(IReadOnlyCollection<RunPayrollItem> items, string monthYear, int year, int month)
	{
		var ids = items.Select(x => x.EmployeeId).ToArray();
		// Both sides of a rehire are needed: the new record for overlap, the earlier one for the monthly limits.
		var linked = await ReadPeriodsAsync(x => x.PreviousEmploymentId != null &&
			(Enumerable.Contains(ids, x.Id) || Enumerable.Contains(ids, x.PreviousEmploymentId.Value)));
		if (linked.Count == 0) return;

		var periods = linked.ToDictionary(x => x.Id);
		await LoadEarlierPeriodsAsync(periods);
		var paidUntil = await ReadPaidUntilAsync(periods.Keys.ToArray(), monthYear, PayrollRunRules.GetPayrollMonthEndDate(year, month));
		var successors = linked.ToDictionary(x => x.PreviousId!.Value);
		foreach (var item in items)
		{
			var period = periods.GetValueOrDefault(item.EmployeeId);
			if (period?.PreviousId is not null && EarlierPeriods(period, periods).Any(earlier =>
					paidUntil.TryGetValue(earlier.Id, out var lastPaid) && lastPaid >= period.Joining))
				item.IssueCodes.Add(IssueCodes.PreviousEmploymentPayOverlap);

			var earlierInMonth = period?.PreviousId is { } previous && InMonth(period.Joining) && InMonth(periods.GetValueOrDefault(previous)?.LastDay);
			var laterInMonth = successors.TryGetValue(item.EmployeeId, out var next) && InMonth(next.Joining) && InMonth(period?.LastDay);
			if (earlierInMonth || laterInMonth) item.IssueCodes.Add(IssueCodes.SameMonthRehireReview);
		}

		bool InMonth(DateOnly? date) => date is { } day && day.Year == year && day.Month == month;
	}

	/// <summary>A corrected earlier payslip changes what the returning record may be paid in that month.</summary>
	internal async Task InvalidateReturningPayrollAsync(Guid employeeId, string monthYear)
	{
		var returning = new List<Guid>();
		for (Guid? current = employeeId; current is not null;)
		{
			var previous = current.Value;
			current = await queries.FirstOrDefaultAsync((await employees.GetQueryableAsync())
				.Where(x => x.PreviousEmploymentId == previous).Select(x => (Guid?) x.Id));
			if (current is { } next) returning.Add(next);
		}
		if (returning.Count == 0) return;

		await reviews.InvalidateMonthAsync(returning, monthYear);
		foreach (var run in await runs.GetListAsync(x => x.Month == monthYear &&
			(x.Status == "QUEUED" || x.Status == "RUNNING" || x.Status == "SUCCEEDED")))
		{
			run.Supersede(clock.Now);
			await runs.UpdateAsync(run);
		}
	}

	internal async Task<DateOnly?> FindPaidUntilAsync(Guid employeeId, string monthYear)
	{
		var (year, month, _) = PayrollRunRules.ParseMonth(monthYear);
		var paid = await ReadPaidUntilAsync([employeeId], monthYear, PayrollRunRules.GetPayrollMonthEndDate(year, month));
		return paid.TryGetValue(employeeId, out var lastDay) ? lastDay : null;
	}

	private static IEnumerable<Period> EarlierPeriods(Period period, Dictionary<Guid, Period> periods)
	{
		var seen = new HashSet<Guid> { period.Id };
		while (period.PreviousId is { } previous && seen.Add(previous) && periods.TryGetValue(previous, out var earlier))
		{
			yield return earlier;
			period = earlier;
		}
	}

	private async Task LoadEarlierPeriodsAsync(Dictionary<Guid, Period> periods)
	{
		// Usually one step. A person may leave and return more than once in the same month.
		while (true)
		{
			var missing = periods.Values.Where(x => x.PreviousId is { } previous && !periods.ContainsKey(previous))
				.Select(x => x.PreviousId!.Value).Distinct().ToArray();
			if (missing.Length == 0) return;
			var loaded = await ReadPeriodsAsync(x => Enumerable.Contains(missing, x.Id));
			if (loaded.Count == 0) return;
			foreach (var period in loaded) periods[period.Id] = period;
		}
	}

	private async Task<List<Period>> ReadPeriodsAsync(System.Linq.Expressions.Expression<Func<Employee, bool>> filter) =>
		await queries.ToListAsync((await employees.GetQueryableAsync()).Where(filter)
			.Select(x => new Period(x.Id, x.PreviousEmploymentId, x.DateOfJoining, x.StatusEffectiveDate)));

	private async Task<Dictionary<Guid, DateOnly>> ReadPaidUntilAsync(Guid[] ids, string monthYear, DateOnly monthEnd)
	{
		var paid = (await slips.GetIssuedSummariesAsync(monthYear, ids)).Select(x => x.EmployeeId).ToArray();
		if (paid.Length == 0) return [];
		// Rows saved before the day was recorded count as a full month, so an unknown date never allows double pay.
		var result = paid.ToDictionary(x => x, _ => monthEnd);
		foreach (var row in await queries.ToListAsync((await snapshots.GetQueryableAsync())
			.Where(x => x.MonthYear == monthYear && Enumerable.Contains(paid, x.EmployeeId) && x.LastEmploymentDay != null)
			.Select(x => new { x.EmployeeId, x.LastEmploymentDay })))
			result[row.EmployeeId] = row.LastEmploymentDay!.Value;

		// A payslip corrected through a later month keeps its original snapshot; the correction holds the current dates.
		var settled = await queries.ToListAsync((await corrections.GetQueryableAsync())
			.Where(x => x.SourceMonth == monthYear && x.Status == "APPLIED" && x.SettlementMonth != null &&
				Enumerable.Contains(paid, x.EmployeeId))
			.OrderBy(x => x.CompletedAt).Select(x => new { x.EmployeeId, x.CandidateJson }));
		foreach (var row in settled)
			result[row.EmployeeId] = JsonSerializer.Deserialize<RunPayrollItem>(row.CandidateJson!)!.LastEmploymentDay ?? monthEnd;
		return result;
	}
}
