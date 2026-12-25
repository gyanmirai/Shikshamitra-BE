using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Statutory;

namespace ShikshaMitra.HR.Payroll.Services;

public static partial class PayrollComputation
{
	private static (Guid? RuleId, int? Version, PayrollSchemeApplication? Application) CalculateProvidentFund(
		IReadOnlyList<EmployeePayrollComponent> components, IReadOnlyList<PayrollComputedLineItem> earnings,
		PayrollStatutoryRuleSet? statutoryRules, bool pfHandledExternally, List<PayrollComputedLineItem> deductions,
		List<PayrollComputedEmployerContribution> employerContributions, List<string> statutoryIssueCodes)
	{
		Guid? pfRuleId = null;
		int? pfRuleVersion = null;
		var pfSource = components.FirstOrDefault(x =>
			!x.IsEarning && x.SemanticType == Templates.PayrollComponentSemanticType.EmployeeProvidentFund);
		var pfRule = pfHandledExternally ? null : statutoryRules?.ProvidentFund;
		PayrollSchemeApplication? pfApplication = null;
		if (pfSource != null && pfRule is { IsActive: true })
		{
			var eligibleEarnings = earnings.Where(x => PayrollProvidentFundBasis.IsEligible(x.Source, pfRule.ContributionBasis)).ToList();
			if (eligibleEarnings.Count == 0)
				statutoryIssueCodes.Add(RunPayroll.IssueCodes.PfWageBasisRequired);
			var regularPay = earnings.Where(x => !x.Source.IsTemp).Sum(x => x.Amount);
			var included = eligibleEarnings.Sum(x => x.Amount);
			var contributionBase = statutoryRules?.PfPeriod is { } period
				? period.Contribution(regularPay, included, pfRule.WageCeiling)
				: Math.Min(Math.Max(0m, included), pfRule.WageCeiling ?? decimal.MaxValue);

			var employeePf = Math.Round(contributionBase * pfRule.EmployeePercentage / 100m, 0, MidpointRounding.AwayFromZero);
			var employerPf = Math.Round(contributionBase * pfRule.EmployerPercentage / 100m, 0, MidpointRounding.AwayFromZero);
			if (statutoryRules?.StatutoryProfile is { } profile)
			{
				pfApplication = PayrollSchemeApplication.Decide("PF", profile.ApplyPf, profile.PfNumber, true, employeePf, employerPf, profile.PfDisabledReason) with { ContributionWages = contributionBase };
				employeePf = pfApplication.AppliedEmployeeAmount;
				employerPf = pfApplication.AppliedEmployerAmount;
			}
			if (employeePf > 0m)
			{
				deductions.Add(new PayrollComputedLineItem(pfSource, employeePf));
			}

			if (employerPf > 0m)
			{
				employerContributions.Add(new PayrollComputedEmployerContribution(
					$"Employer Provident Fund - {pfRule.Name}", employerPf, pfRule.Id, pfRule.Version));
			}

			pfRuleId = pfRule.Id;
			pfRuleVersion = pfRule.Version;
		}
		return (pfRuleId, pfRuleVersion, pfApplication);
	}

	private static (Guid? RuleId, int? Version) CalculateProfessionalTax(
		IReadOnlyList<EmployeePayrollComponent> components, PayrollStatutoryRuleSet? statutoryRules,
		decimal totalEarnings, List<PayrollComputedLineItem> deductions, List<string> statutoryIssueCodes)
	{
		Guid? ptRuleId = null;
		int? ptRuleVersion = null;
		var ptSource = components.FirstOrDefault(x =>
			!x.IsEarning && x.SemanticType == Templates.PayrollComponentSemanticType.ProfessionalTax);
		if (ptSource != null && statutoryRules?.IsAfterEmployment != true)
		{
			var slab = statutoryRules?.ProfessionalTaxSlabs
				.Where(x => x.IsActive &&
					totalEarnings >= x.FromSalary &&
					(!x.ToSalary.HasValue || totalEarnings <= x.ToSalary.Value))
				.OrderByDescending(x => x.EffectiveFrom)
				.ThenByDescending(x => x.Version)
				.FirstOrDefault();
			if (slab == null)
			{
				statutoryIssueCodes.Add(RunPayroll.IssueCodes.ProfessionalTaxRuleRequired);
			}
			else if (!statutoryRules!.IsEmploymentCessationMonth || slab.DeductInCessationMonth)
			{
				deductions.Add(new PayrollComputedLineItem(ptSource, Round(slab.TaxAmount)));
				ptRuleId = slab.Id;
				ptRuleVersion = slab.Version;
			}
		}
		return (ptRuleId, ptRuleVersion);
	}
}
