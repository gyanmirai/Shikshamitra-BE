using System;
using System.Collections.Generic;
using ShikshaMitra.HR.Payroll.RunPayroll;

namespace ShikshaMitra.HR.Payroll.Statutory;

/// <summary>Flags payroll without an income tax deduction when the estimated salary suggests tax is due.</summary>
public static class SalaryTdsReview
{
	/// <summary>Both a possible shortfall and missing rules need a decision before payroll can be issued.</summary>
	public static IReadOnlyList<string> DecisionIssues { get; } =
		Array.AsReadOnly<string>([IssueCodes.TdsReviewRequired, IssueCodes.TdsRulesUnavailable]);

	/// <summary>Adds issued earnings, this month's earnings and a full month's pay for each month left to March.</summary>
	public static decimal EstimateAnnualSalary(int month, decimal issuedEarnings, decimal currentEarnings,
		decimal fullMonthSalary, bool isFinalMonth)
	{
		var monthsLeft = isFinalMonth ? 0 : month < 4 ? 3 - month : 15 - month;
		return Math.Round(issuedEarnings + currentEarnings + monthsLeft * fullMonthSalary, 0, MidpointRounding.AwayFromZero);
	}

	/// <returns>The payroll issue for a row that has no income tax deduction, or null when no tax is due.</returns>
	public static string? FindIssue(SalaryTdsPolicy? policy, int year, int month, decimal annualSalary, decimal withheld)
	{
		if (annualSalary <= 0m) return null;
		if (policy?.Covers(year, month) != true) return IssueCodes.TdsRulesUnavailable;
		if (annualSalary > policy.Schedule.MaximumAnnualSalary) return IssueCodes.TdsReviewRequired;
		var prior = Math.Round(withheld, 0, MidpointRounding.AwayFromZero);
		if (SalaryTdsCalculator.Calculate(policy, year, month, annualSalary, 0m).AnnualTax <= prior) return null;
		return SalaryTdsCalculator.Calculate(policy, year, month, annualSalary, prior).MonthlyTax > 0m ? IssueCodes.TdsReviewRequired : null;
	}

	/// <summary>Returns the April to March tax year, identified by its first calendar year.</summary>
	public static int TaxYear(int year, int month) => month < 4 ? year - 1 : year;
}
