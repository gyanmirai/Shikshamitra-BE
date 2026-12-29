using System;
using System.Text.RegularExpressions;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.Statutory;

// Resident salary-only cases. Surcharge and declaration scenarios require a manual decision.
public static class SalaryTdsCalculator
{
	public static bool IsIncomeTax(string name) =>
		name.Replace(" ", "").Replace(".", "").ToUpperInvariant() is
			"TDS" or "TAXDEDUCTEDATSOURCE" or "INCOMETAX" or "INCOMETAX(TDS)" or "INCOMETAXTDS";

	/// <summary>Also finds TDS that a later payroll withheld for an earlier month, shown as "TDS (yyyy-MM correction)".</summary>
	public static bool IsWithheldIncomeTax(string name) => IsIncomeTax(SettledLine.Replace(name, string.Empty));

	private static readonly Regex SettledLine = new(@" \(\d{4}-\d{2} correction\)$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

	public static SalaryTdsResult Calculate(SalaryTdsPolicy? policy, int year, int month, decimal annualSalary, decimal priorWithholding)
	{
		if (policy?.Covers(year, month) != true || annualSalary <= 0m || annualSalary > policy.Schedule.MaximumAnnualSalary || priorWithholding < 0m ||
			decimal.Round(annualSalary, 2) != annualSalary || decimal.Round(priorWithholding, 0) != priorWithholding)
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);

		var schedule = policy.Schedule;
		var taxable = NearestTen(Math.Max(0m, annualSalary - schedule.StandardDeduction));
		var tax = 0m;
		for (var i = 0; i < schedule.Bands.Length; i++)
		{
			var band = schedule.Bands[i];
			if (taxable <= band.From) break;
			var top = i + 1 < schedule.Bands.Length ? Math.Min(taxable, schedule.Bands[i + 1].From) : taxable;
			tax += (top - band.From) * band.Rate;
		}
		// The resident rebate includes marginal relief at the threshold.
		tax = Math.Min(tax, Math.Max(0m, taxable - schedule.RebateThreshold));
		var liability = NearestTen(tax * (1m + schedule.CessRate));
		if (priorWithholding > liability) throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		var remaining = month < 4 ? 4 - month : 16 - month;
		var amount = Math.Round((liability - priorWithholding) / remaining, 0, MidpointRounding.AwayFromZero);
		return new(taxable, liability, remaining, amount);
	}

	private static decimal NearestTen(decimal amount) => Math.Round(amount / 10m, 0, MidpointRounding.AwayFromZero) * 10m;
}

public sealed record SalaryTdsResult(decimal TaxableIncome, decimal AnnualTax, int RemainingMonths, decimal MonthlyTax);
