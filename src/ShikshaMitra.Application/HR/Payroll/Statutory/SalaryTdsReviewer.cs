using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.Statutory;

/// <summary>Finds payroll rows that may need TDS, using salary already issued in the tax year.</summary>
public class SalaryTdsReviewer(ISalarySlipRepository slips, IRepository<SalaryTdsDecision, Guid> decisions,
	SalaryTdsRuleReader rules, IEmployeeRepository employmentRecords, IAsyncQueryableExecuter queries) : ITransientDependency
{
	// Corrections recheck increases and removals while leaving historical untaxed months correctable.
	internal async Task AddIssuesAsync(List<RunPayrollItem> items, IReadOnlyCollection<Employee> employees, int year, int month)
	{
		var issues = await FindOpenIssuesAsync(items, employees, year, month);
		foreach (var item in items)
			if (issues.TryGetValue(item.EmployeeId, out var issue)) item.IssueCodes.Add(issue);
	}

	// Payslips issued for earlier months after a row was calculated can bring it over the limit.
	internal async Task<bool> BlocksLockAsync(IReadOnlyCollection<RunPayrollItem> items, IReadOnlyCollection<Employee> employees, int year, int month) =>
		(await FindOpenIssuesAsync(items, employees, year, month)).Count > 0;

	private Task<Dictionary<Guid, string>> FindOpenIssuesAsync(IReadOnlyCollection<RunPayrollItem> items,
		IReadOnlyCollection<Employee> employees, int year, int month)
		=> FindOpenIssuesAsync(PendingRows(items, year, month), employees, year, month);

	internal static List<SalaryTdsRow> PendingRows(IEnumerable<RunPayrollItem> items, int year, int month)
	{
		// Nothing can be deducted from a month without pay. The next paid month is still checked.
		var monthKey = MonthKey(year, month);
		return items.Where(item => !item.IsLocked && item.TotalEarnings > 0m && !HasReviewedWithholding(item, monthKey))
			.Select(item => new SalaryTdsRow(item.EmployeeId, item.TotalEarnings, item.FullGrossSalary)).ToList();
	}

	internal async Task<Dictionary<Guid, string>> FindOpenIssuesAsync(IReadOnlyCollection<SalaryTdsRow> pending,
		IReadOnlyCollection<Employee> employees, int year, int month)
	{
		if (pending.Count == 0) return [];
		var estimates = await EstimateAsync(pending, employees, year, month);
		var flagged = await FindIssuesAsync(estimates, employees, year, month);
		if (flagged.Count == 0) return flagged;
		var taxYear = SalaryTdsReview.TaxYear(year, month);
		var owners = await ReadEmploymentRecordsAsync(flagged.Keys.ToArray(), employees);
		var ids = owners.Keys.ToArray();
		var decided = (await decisions.GetListAsync(x => x.TaxYear == taxYear && Enumerable.Contains(ids, x.EmployeeId)))
			.Where(x => x.Covers(estimates[owners[x.EmployeeId]])).Select(x => owners[x.EmployeeId]);
		foreach (var id in decided) flagged.Remove(id);
		return flagged;
	}

	internal static bool IsWithholding(RunPayrollComponentItem line) =>
		line.Amount > 0m && line.SemanticType == ReviewedSalaryTds.SemanticType;

	private static bool HasReviewedWithholding(RunPayrollItem item, string month) =>
		item.DeductionComponents.Any(line => IsWithholding(line) && line.SourceLineId is { } id && id != Guid.Empty &&
			item.PayrollAdjustments.Any(adjustment => adjustment.Id == id && adjustment.EmployeeId == item.EmployeeId &&
				adjustment.MonthYear == month && !adjustment.IsSystemGenerated && !adjustment.IsEarning &&
				adjustment.Amount == line.Amount && ReviewedSalaryTds.IsWithholding(adjustment.SourceType) &&
				!string.IsNullOrWhiteSpace(adjustment.Reason)));

	internal async Task<Dictionary<Guid, decimal>> EstimateAsync(IReadOnlyCollection<SalaryTdsRow> rows,
		IReadOnlyCollection<Employee> employees, int year, int month)
	{
		var owners = await ReadEmploymentRecordsAsync(rows.Select(x => x.EmployeeId).ToArray(), employees);
		var issued = (await slips.GetIssuedEarningsAsync(EarlierMonths(year, month), owners.Keys.ToArray()))
			.Concat(await slips.GetIssuedEarningsAsync([MonthKey(year, month)], EarlierRecords(owners)))
			.GroupBy(x => owners[x.Key]).ToDictionary(x => x.Key, x => x.Sum(paid => paid.Value));
		var leaving = employees.Where(x => EmployeeLifecycleEligibility.IsEmploymentCessationMonth(x, year, month)).Select(x => x.Id).ToHashSet();
		return rows.ToDictionary(x => x.EmployeeId, x => SalaryTdsReview.EstimateAnnualSalary(month,
			issued.GetValueOrDefault(x.EmployeeId), x.Earnings, x.FullMonthSalary, leaving.Contains(x.EmployeeId)));
	}

	private async Task<Dictionary<Guid, string>> FindIssuesAsync(Dictionary<Guid, decimal> estimates,
		IReadOnlyCollection<Employee> employees, int year, int month)
	{
		var policy = await rules.ReadAsync(year, month);
		var issues = estimates.Select(x => (x.Key, Issue: SalaryTdsReview.FindIssue(policy, year, month, x.Value, 0m)))
			.Where(x => x.Issue != null).ToDictionary(x => x.Key, x => x.Issue!);
		// Read deduction lines only for staff who may owe tax.
		var taxable = issues.Where(x => x.Value == IssueCodes.TdsReviewRequired &&
			estimates[x.Key] <= policy?.Schedule.MaximumAnnualSalary).Select(x => x.Key).ToArray();
		if (taxable.Length == 0) return issues;
		var owners = await ReadEmploymentRecordsAsync(taxable, employees);
		var withheld = (await slips.GetIssuedDeductionsAsync(EarlierMonths(year, month), owners.Keys.ToArray()))
			.Concat(await slips.GetIssuedDeductionsAsync([MonthKey(year, month)], EarlierRecords(owners)))
			.ToLookup(x => owners[x.Key], x => x.SelectMany(lines => lines)
				.Where(line => ReviewedSalaryTds.WasWithheld(line.SemanticType, line.ClassificationVersion, line.Name))
				.Sum(line => line.Amount));
		foreach (var id in taxable)
			if (SalaryTdsReview.FindIssue(policy, year, month, estimates[id], withheld[id].Sum()) == null) issues.Remove(id);
		return issues;
	}

	/// <summary>Maps each payroll employee, and every earlier employment record of the same person, to the payroll employee.</summary>
	private async Task<Dictionary<Guid, Guid>> ReadEmploymentRecordsAsync(IReadOnlyCollection<Guid> ids, IReadOnlyCollection<Employee> employees)
	{
		var owners = ids.ToDictionary(id => id, id => id);
		var earlier = employees.Where(x => x.PreviousEmploymentId.HasValue && owners.ContainsKey(x.Id))
			.ToDictionary(x => x.PreviousEmploymentId!.Value, x => x.Id);
		// Usually no step or one. A person may leave and return more than once in a tax year.
		while (earlier.Count > 0)
		{
			var recordIds = earlier.Keys.ToArray();
			foreach (var (record, owner) in earlier) owners.TryAdd(record, owner);
			earlier = (await queries.ToListAsync((await employmentRecords.GetQueryableAsync())
				.Where(x => Enumerable.Contains(recordIds, x.Id) && x.PreviousEmploymentId != null)
				.Select(x => new { x.Id, x.PreviousEmploymentId })))
				.Where(x => !owners.ContainsKey(x.PreviousEmploymentId!.Value))
				.ToDictionary(x => x.PreviousEmploymentId!.Value, x => owners[x.Id]);
		}
		return owners;
	}

	// A person who leaves and returns within the month can already have a payslip for it on the earlier record.
	private static Guid[] EarlierRecords(Dictionary<Guid, Guid> owners) =>
		owners.Where(x => x.Key != x.Value).Select(x => x.Key).ToArray();

	private static string[] EarlierMonths(int year, int month) => Enumerable.Range(0, (month + 8) % 12)
		.Select(offset => new DateTime(SalaryTdsReview.TaxYear(year, month), 4, 1).AddMonths(offset))
		.Select(earlier => MonthKey(earlier.Year, earlier.Month)).ToArray();

	private static string MonthKey(int year, int month) => FormattableString.Invariant($"{year:0000}-{month:00}");
}

internal sealed record SalaryTdsRow(Guid EmployeeId, decimal Earnings, decimal FullMonthSalary);

/// <summary>Compare corrected pay with the issued slip, including increases from attendance edits.</summary>
internal sealed record CorrectionWithholdingBasis(decimal OriginalEarnings, bool HadWithholding)
{
	internal bool RequiresReview(RunPayrollItem candidate) =>
		candidate.TotalEarnings > OriginalEarnings ||
		(HadWithholding && !candidate.DeductionComponents.Any(SalaryTdsReviewer.IsWithholding));
}
