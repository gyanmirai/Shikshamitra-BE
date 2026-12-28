using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;

namespace ShikshaMitra.HR.Reports;

internal sealed record PayrollStatutoryStaff(DateOnly? DateOfBirth = null, DateOnly? LeavingDate = null, string? State = null);

/// <summary>Turns one issued payslip into a PF, ESI or professional tax row. Missing answers stay empty and are listed, never assumed.</summary>
internal static partial class PayrollStatutoryReportRows
{
	private const decimal PensionPercentage = 8.33m;
	private const int PensionAge = 58;

	[GeneratedRegex(@"\((\d{4}-\d{2}) correction\)$")]
	private static partial Regex CorrectionLabel();

	internal static Dictionary<string, object?>? Build(string source, SalarySlipDto facts, PayrollStatutoryStaff staff) => source switch
	{
		HrReportDataSources.PayrollProvidentFund => ProvidentFund(facts, staff),
		HrReportDataSources.PayrollStateInsurance => StateInsurance(facts, staff),
		HrReportDataSources.PayrollProfessionalTax => ProfessionalTax(facts, staff),
		_ => throw HrReportingEngine.Invalid("Choose a supported dataset.")
	};

	private static Dictionary<string, object?>? ProvidentFund(SalarySlipDto facts, PayrollStatutoryStaff staff)
	{
		var pf = facts.StatutoryApplication?.ProvidentFund;
		var applies = pf is { Apply: true, Eligible: true };
		var corrections = Corrections(facts, "Provident");
		if (!applies && corrections.Months.Count == 0) return null;

		var checks = new List<string>();
		var uan = facts.UanNumber ?? facts.StatutoryApplication?.Profile.UanNumber;
		if (!PayrollSchemeApplication.HasNumber(uan)) checks.Add("UAN is missing.");
		var month = Month(facts);
		var wages = applies ? pf!.ContributionWages : 0m;
		var staffShare = applies ? pf!.AppliedEmployeeAmount : 0m;
		var schoolShare = applies ? pf!.AppliedEmployerAmount : 0m;
		var limitedWages = wages is { } value ? WagesWithinLimit(value, month) : null;
		decimal? pensionWages = 0m, pension = 0m, schoolPfShare = schoolShare;
		if (applies)
		{
			if (wages == null) checks.Add("PF wages are not saved on this payslip.");
			else if (limitedWages == null) checks.Add("September 2026 had two wage limits. Work out pension and EDLI wages by hand.");
			if (wages != null && schoolShare != Rupees(wages * 12m / 100m) && schoolShare != Rupees(wages * 10m / 100m))
				checks.Add("School PF is not 10% or 12% of PF wages. Check the pension split.");
			var member = facts.StatutoryApplication!.Profile.PensionMember;
			if (member == null) checks.Add("Pension membership is not answered.");
			if (member == true && staff.DateOfBirth is { } born && born.AddYears(PensionAge) < month.AddMonths(1))
				checks.Add("Aged 58 or over. Confirm that pension contributions still apply.");
			if (member != false)
			{
				pensionWages = member == true ? limitedWages : null;
				pension = Rupees(pensionWages * PensionPercentage / 100m);
				schoolPfShare = schoolShare - pension;
				if (schoolPfShare < 0m)
				{
					checks.Add("School PF is lower than the pension share.");
					schoolPfShare = null;
				}
			}
			if (JoinedIn(facts, month)) checks.Add("Joined this month. Check the unpaid days.");
			if (InMonth(staff.LeavingDate, month)) checks.Add("Left this month. Check the unpaid days and exit date.");
		}

		var row = Row(facts, corrections, checks);
		row["uanNumber"] = uan;
		row["pfNumber"] = facts.EpfNumber ?? facts.StatutoryApplication?.Profile.PfNumber;
		row["grossWages"] = MonthEarnings(facts);
		row["pfWages"] = wages;
		row["pensionWages"] = pensionWages;
		row["edliWages"] = limitedWages;
		row["staffPf"] = staffShare;
		row["schoolPf"] = schoolShare;
		row["pensionShare"] = pension;
		row["schoolPfShare"] = schoolPfShare;
		row["unpaidDays"] = facts.LopDays;
		return row;
	}

	private static Dictionary<string, object?>? StateInsurance(SalarySlipDto facts, PayrollStatutoryStaff staff)
	{
		var esi = facts.StatutoryApplication?.EmployeeStateInsurance;
		var applies = esi is { Apply: true, Eligible: true };
		var corrections = Corrections(facts, "Insurance");
		if (!applies && corrections.Months.Count == 0) return null;

		var checks = new List<string>();
		var number = facts.EmployeeStateInsuranceNumber ?? facts.StatutoryApplication?.Profile.EsicInsuranceNumber;
		if (!PayrollSchemeApplication.HasNumber(number)) checks.Add("Insurance number is missing.");
		if (applies)
		{
			if (facts.PayableDays is 0m) checks.Add("No paid days. The ESIC portal asks for a reason.");
			if (InMonth(staff.LeavingDate, Month(facts))) checks.Add("Left this month. The ESIC portal asks for the last working day.");
		}

		var staffShare = applies ? esi!.AppliedEmployeeAmount : 0m;
		var schoolShare = applies ? esi!.AppliedEmployerAmount : 0m;
		var row = Row(facts, corrections, checks);
		row["insuranceNumber"] = number;
		row["paidDays"] = facts.PayableDays;
		row["esiWages"] = applies ? facts.EmployeeStateInsuranceWages : 0m;
		row["staffEsi"] = staffShare;
		row["schoolEsi"] = schoolShare;
		row["totalEsi"] = staffShare + schoolShare;
		row["governmentEsi"] = applies ? facts.EmployeeStateInsuranceGovernmentContribution : 0m;
		row["contributionPeriodStart"] = Date(facts.EmployeeStateInsuranceContributionPeriodStart);
		row["contributionPeriodEnd"] = Date(facts.EmployeeStateInsuranceContributionPeriodEnd);
		return row;
	}

	private static Dictionary<string, object?>? ProfessionalTax(SalarySlipDto facts, PayrollStatutoryStaff staff)
	{
		var corrections = Corrections(facts, "Professional");
		var tax = facts.StatutoryDeductionAmounts?.GetValueOrDefault("pt");
		if (facts.ProfessionalTaxRuleId == null && tax is null or 0m && corrections.Months.Count == 0) return null;

		var checks = new List<string>();
		if (string.IsNullOrWhiteSpace(staff.State)) checks.Add("State is missing.");
		if (tax == null) checks.Add("Professional tax is not saved separately on this payslip.");
		var row = Row(facts, corrections, checks);
		row["state"] = string.IsNullOrWhiteSpace(staff.State) ? null : staff.State;
		row["monthEarnings"] = MonthEarnings(facts);
		row["professionalTax"] = tax;
		return row;
	}

	/// <summary>
	/// PF wages within the pension and EDLI limit. September 2026 has two limits, and a payslip above the lowest
	/// possible blended amount does not show how the wages were split, so the answer is null.
	/// </summary>
	private static decimal? WagesWithinLimit(decimal wages, DateOnly month)
	{
		var period = new PfWagePeriod(month.ToDateTime(TimeOnly.MinValue));
		if (!period.IsTransition) return Math.Min(wages, period.Ceiling);
		return wages <= Math.Round(period.Ceiling * 14m / 30m, 2, MidpointRounding.AwayFromZero) ? wages : null;
	}

	private static Dictionary<string, object?> Row(SalarySlipDto facts, (decimal Amount, List<string> Months) corrections, List<string> checks)
	{
		if (corrections.Months.Count > 0)
			checks.Add($"Includes a correction for {string.Join(", ", corrections.Months)}. File it with that month.");
		return new()
		{
			["month"] = facts.MonthYear,
			["employeeCode"] = facts.EmployeeCode,
			["employeeName"] = facts.EmployeeName,
			["payrollDepartment"] = facts.Department,
			["earlierCorrections"] = corrections.Amount,
			["needsCheck"] = checks.Count > 0,
			["checks"] = checks.Count == 0 ? "None" : string.Join(" ", checks)
		};
	}

	/// <summary>Differences for earlier months that were settled in this payslip. They belong to the earlier return.</summary>
	private static (decimal Amount, List<string> Months) Corrections(SalarySlipDto facts, string scheme)
	{
		List<(string Month, decimal Amount)> Lines(List<SalarySlipLineItemDto> lines, int sign) => lines
			.Where(x => x.IsTemp && x.Name.Contains(scheme, StringComparison.OrdinalIgnoreCase))
			.Select(x => (Label: CorrectionLabel().Match(x.Name), x.Amount)).Where(x => x.Label.Success)
			.Select(x => (x.Label.Groups[1].Value, sign * x.Amount)).ToList();
		var found = Lines(facts.Deductions, 1).Concat(Lines(facts.Earnings, -1)).Concat(Lines(facts.EmployerContributions, 1)).ToList();
		return (found.Sum(x => x.Amount), found.Select(x => x.Month).Distinct().Order(StringComparer.Ordinal).ToList());
	}

	private static decimal MonthEarnings(SalarySlipDto facts) =>
		facts.TotalEarning - facts.Earnings.Where(x => x.IsTemp && CorrectionLabel().IsMatch(x.Name)).Sum(x => x.Amount);

	private static DateOnly Month(SalarySlipDto facts) =>
		DateOnly.ParseExact(facts.MonthYear + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
	private static DateOnly? Date(DateTime? value) => value.HasValue ? DateOnly.FromDateTime(value.Value) : null;
	private static bool InMonth(DateOnly? date, DateOnly month) => date is { } value && value.Year == month.Year && value.Month == month.Month;
	private static bool JoinedIn(SalarySlipDto facts, DateOnly month) => InMonth(facts.DateOfJoining, month) && facts.DateOfJoining!.Value.Day > 1;
	private static decimal? Rupees(decimal? amount) => amount is { } value ? Math.Round(value, 0, MidpointRounding.AwayFromZero) : null;
}
