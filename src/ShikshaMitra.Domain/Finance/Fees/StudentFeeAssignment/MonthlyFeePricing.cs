using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms.Services;
using ShikshaMitra.Domain.Finance.Policies;

namespace ShikshaMitra.Finance.Fees.StudentFeeAssignment;

public static class MonthlyFeePricing
{
	public static bool IsMonthlySchedule(IReadOnlyList<ResolvedInstallment> installments) =>
		installments.Count > 0 &&
		installments.All(row => MonthKey(row.CoverageStartDate) == MonthKey(row.CoverageEndDate)) &&
		installments.Select(row => MonthKey(row.CoverageStartDate)).Distinct().Count() == installments.Count;

	public static decimal AmountPerInstallment(decimal rate) => WholeRupeeAmounts.RoundUp(rate);

	public static bool SupportsMonthlyPricing(IReadOnlyList<ResolvedInstallment> installments)
	{
		var ordered = installments.OrderBy(row => row.CoverageStartDate).ToArray();
		return ordered.Length > 0 && ordered.Zip(ordered.Skip(1)).All(pair =>
			MonthKey(pair.First.CoverageEndDate) < MonthKey(pair.Second.CoverageStartDate));
	}

	public static bool HasEqualMonthlyShares(IReadOnlyList<ResolvedInstallment> installments)
	{
		if (!IsMonthlySchedule(installments) || installments.Sum(row => row.AllocationPercentage) != 100m)
			return false;
		var equalShare = 100m / installments.Count;
		var firstShare = installments[0].AllocationPercentage;
		return Math.Abs(firstShare - equalShare) < .01m &&
			installments.Take(installments.Count - 1).All(row => row.AllocationPercentage == firstShare);
	}

	public static decimal[] AllocateEqual(decimal total, int count)
	{
		var amount = decimal.Floor(total / count);
		var amounts = Enumerable.Repeat(amount, count).ToArray();
		amounts[^1] = total - amount * (count - 1);
		return amounts;
	}

	public static decimal FullYearAmount(
		IReadOnlyList<ResolvedInstallment> installments, decimal rate, DateTime yearStart, DateTime yearEnd) =>
		installments.Sum(row => MonthsCovered(row.CoverageStartDate, row.CoverageEndDate, yearStart, yearEnd).Count() * AmountPerInstallment(rate));

	public static ProrationCalculationResult CalculateTerm(
		ProrationPolicyCalculationService calculator, ProrationPolicyRuleSnapshot rule, decimal rate,
		DateTime coverageStart, DateTime coverageEnd, DateTime yearStart, DateTime yearEnd, DateTime start, DateTime end)
	{
		var months = MonthsCovered(coverageStart, coverageEnd, yearStart, yearEnd).ToArray();
		if (months.Length == 1)
			return Calculate(calculator, rule, rate, months[0].Start, months[0].End, start, end);
		var scheduled = months.Length * AmountPerInstallment(rate);
		var raw = months.Sum(month =>
			Calculate(calculator, rule, rate, month.Start, month.End, start, end).RawAmount);
		var evidence = calculator.Calculate(rule with { RuleType = ProrationRuleType.Daily, EarlyWithdrawalRuleType = ProrationRuleType.Daily },
			scheduled, coverageStart, coverageEnd, start, end);
		return evidence with { ProratedAmount = WholeRupeeAmounts.RoundUp(raw), RawAmount = raw,
			Factor = scheduled == 0 ? 0 : raw / scheduled, RuleType = rule.RuleType,
			Explanation = "Monthly service charges calculated using the assigned policy and grouped into the published installment." };
	}

	private static IEnumerable<(DateTime Start, DateTime End)> MonthsCovered(
		DateTime coverageStart, DateTime coverageEnd, DateTime yearStart, DateTime yearEnd)
	{
		var start = coverageStart.Date > yearStart ? coverageStart.Date : yearStart;
		var end = coverageEnd.Date < yearEnd ? coverageEnd.Date : yearEnd;
		if (start > end) yield break;
		for (var month = new DateTime(start.Year, start.Month, 1); month <= end; month = month.AddMonths(1))
		{
			var monthEnd = month.AddMonths(1).AddDays(-1);
			yield return (month > start ? month : start, monthEnd < end ? monthEnd : end);
		}
	}

	public static ProrationCalculationResult Calculate(
		ProrationPolicyCalculationService calculator,
		ProrationPolicyRuleSnapshot rule,
		decimal rate,
		DateTime coverageStart,
		DateTime coverageEnd,
		DateTime serviceStart,
		DateTime serviceEnd)
	{
		// Legacy monthly cutoff governs admission; legacy withdrawal uses the full service month.
		if (rule.RuleType == ProrationRuleType.MonthlyCutoff && rule.EarlyWithdrawalRuleType == null)
			rule = rule with { EarlyWithdrawalRuleType = ProrationRuleType.FullMonthCharge };
		return calculator.Calculate(rule, AmountPerInstallment(rate), coverageStart, coverageEnd, serviceStart, serviceEnd);
	}

	private static int MonthKey(DateTime date) => date.Year * 12 + date.Month;
}
