using System;
using System.Text.RegularExpressions;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.Statutory;

// TY 2026-27, domestic salary only. AnnualSalary includes salary from previous employers.
// Exclude cases that need special rates, surcharge, declarations or a different tax year.
public static class SalaryTdsCalculator
{
	public const decimal MaximumAnnualSalary = 5_075_000m;

	public static bool Covers(int year, int month) => month is >= 1 and <= 12 && year == (month < 4 ? 2027 : 2026);

	public static bool IsIncomeTax(string name) =>
		name.Replace(" ", "").Replace(".", "").ToUpperInvariant() is
			"TDS" or "TAXDEDUCTEDATSOURCE" or "INCOMETAX" or "INCOMETAX(TDS)" or "INCOMETAXTDS";

	/// <summary>Also finds TDS that a later payroll withheld for an earlier month, shown as "TDS (yyyy-MM correction)".</summary>
	public static bool IsWithheldIncomeTax(string name) => IsIncomeTax(SettledLine.Replace(name, string.Empty));

	private static readonly Regex SettledLine = new(@" \(\d{4}-\d{2} correction\)$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

	public static SalaryTdsResult Calculate(int year, int month, decimal annualSalary, decimal priorWithholding)
	{
		if (!Covers(year, month) || annualSalary is <= 0m or > MaximumAnnualSalary || priorWithholding < 0m ||
			decimal.Round(annualSalary, 2) != annualSalary || decimal.Round(priorWithholding, 0) != priorWithholding)
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);

		var taxable = NearestTen(Math.Max(0m, annualSalary - 75_000m));
		var tax = 0m;
		for (var band = 1; band <= 5; band++)
			tax += Math.Clamp(taxable - band * 400_000m, 0m, 400_000m) * band * .05m;
		tax += Math.Max(0m, taxable - 2_400_000m) * .30m;
		// Resident rebate including marginal relief, followed by health and education cess.
		tax = Math.Min(tax, Math.Max(0m, taxable - 1_200_000m));
		var liability = NearestTen(tax * 1.04m);
		if (priorWithholding > liability) throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		var remaining = month < 4 ? 4 - month : 16 - month;
		var amount = Math.Round((liability - priorWithholding) / remaining, 0, MidpointRounding.AwayFromZero);
		return new(taxable, liability, remaining, amount);
	}

	private static decimal NearestTen(decimal amount) => Math.Round(amount / 10m, 0, MidpointRounding.AwayFromZero) * 10m;
}

public sealed record SalaryTdsResult(decimal TaxableIncome, decimal AnnualTax, int RemainingMonths, decimal MonthlyTax);
