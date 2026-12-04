using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Domain.Finance.Policies;
using Volo.Abp;

namespace ShikshaMitra.Finance.Fees.StudentFeeAssignment;

/// <summary>Service entitlement is independent of installment frequency.</summary>
public static class AssignmentAmountCalculator
{
	public static decimal[] Allocate(decimal total, IReadOnlyList<decimal> percentages)
	{
		if (total < 0 || decimal.Round(total, 2) != total || percentages.Count == 0 ||
			percentages.Any(x => x < 0 || x > 100) || percentages.Sum() != 100m)
			throw new BusinessException(AssignmentErrorCodes.ConfigurationInvalid);
		total = ShikshaMitra.Finance.WholeRupeeAmounts.RoundUp(total);
		var amounts = ShikshaMitra.Finance.WholeRupeeAmounts.Allocate(total, percentages);
		amounts[^1] = total - amounts.Take(amounts.Length - 1).Sum();
		// Tiny totals can make the final residual negative. Remove excess minor units
		// in stable reverse sequence, never generate a negative obligation.
		for (var i = amounts.Length - 2; amounts[^1] < 0 && i >= 0; i--)
		{
			var correction = Math.Min(amounts[i], -amounts[^1]);
			amounts[i] -= correction;
			amounts[^1] += correction;
		}
		return amounts;
	}

	public static ProrationPolicyRuleSnapshot ApplySelectedServicePeriod(
		ProrationPolicyRuleSnapshot rule, DateTime coverageStart, DateTime coverageEnd, DateTime start, DateTime end)
	{
		var admission = rule.ApplyOnAdmission ? rule.RuleType : ProrationRuleType.FullCharge;
		var withdrawal = rule.ApplyOnEarlyWithdrawal
			? rule.EarlyWithdrawalRuleType ?? (rule.RuleType == ProrationRuleType.MonthlyCutoff ? ProrationRuleType.FullMonthCharge : rule.RuleType)
			: ProrationRuleType.FullCharge;
		var useSelectedStart = start > coverageStart && admission == ProrationRuleType.FullCharge;
		var useSelectedEnd = end < coverageEnd && withdrawal == ProrationRuleType.FullCharge;
		if (!useSelectedStart && !useSelectedEnd) return rule;

		return rule with
		{
			RuleType = admission == ProrationRuleType.FullCharge ? ProrationRuleType.FullMonthCharge : admission,
			ApplyOnAdmission = true,
			EarlyWithdrawalRuleType = withdrawal == ProrationRuleType.FullCharge ? ProrationRuleType.FullMonthCharge : withdrawal,
			ApplyOnEarlyWithdrawal = true
		};
	}

	public static ProrationCalculationResult Calculate(
		ProrationPolicyCalculationService calculator, ProrationPolicyRuleSnapshot rule,
		decimal amount, DateTime coverageStart, DateTime coverageEnd, DateTime start, DateTime end)
	{
		if (rule.RuleType != ProrationRuleType.MonthlyCutoff || rule.EarlyWithdrawalRuleType.HasValue ||
			!rule.ApplyOnAdmission || !rule.ApplyOnEarlyWithdrawal)
			return calculator.Calculate(rule, amount, coverageStart, coverageEnd, start, end);
		var periods = new List<(DateTime Start, DateTime End)>();
		for (var month = new DateTime(coverageStart.Year, coverageStart.Month, 1); month <= coverageEnd; month = month.AddMonths(1))
			periods.Add((month < coverageStart ? coverageStart : month,
				month.AddMonths(1).AddDays(-1) > coverageEnd ? coverageEnd : month.AddMonths(1).AddDays(-1)));
		// Monthly-cutoff annual totals have equal charge-period weights, regardless
		// of whether the payment term is annual, quarterly or monthly.
		var raw = 0m;
		foreach (var period in periods)
		{
			var eligibleStart = start > period.Start ? start : period.Start;
			var eligibleEnd = end < period.End ? end : period.End;
			if (eligibleStart > eligibleEnd) continue;
			if (rule.CutoffDay is null or < 1 or > 31)
				throw new BusinessException(AssignmentErrorCodes.ConfigurationInvalid);
			var cutoff = Math.Min(rule.CutoffDay.Value, DateTime.DaysInMonth(period.Start.Year, period.Start.Month));
			var factor = eligibleStart == period.Start || eligibleStart.Day <= cutoff
				? 1m : rule.AfterCutoffAction == ProrationAfterCutoffAction.HalfCharge ? .5m : 0m;
			raw += amount / periods.Count * factor;
		}
		var result = calculator.Calculate(rule with { RuleType = ProrationRuleType.Daily },
			amount, coverageStart, coverageEnd, start, end);
		var rounded = ShikshaMitra.Finance.WholeRupeeAmounts.RoundUp(raw);
		return result with { ProratedAmount = rounded, RawAmount = raw,
			Factor = amount == 0 ? 0 : raw / amount, RuleType = rule.RuleType, RoundingMode = ProrationRoundingMode.RoundUpRupee,
			Explanation = $"Monthly cutoff evaluated across {periods.Count} service months; resulting head charge allocated using the payment term percentages." };
	}
}
