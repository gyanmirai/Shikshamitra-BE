using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;

namespace ShikshaMitra.HR.Payroll.Templates;

internal static partial class SalaryTemplateCalculator
{
	private static (decimal Amount, SalaryLineCalculationDetailDto? Detail) AddProvidentFund(
		SalaryTemplateRule rule,
		TemplatePfRule schedule,
		decimal gross,
		decimal basic,
		IReadOnlyList<SalaryTemplateRule> orderedRules,
		IReadOnlyDictionary<string, decimal> values,
		List<CalculatedSalaryLineDto> employerContributions,
		List<string> trace,
		bool includeBreakdown)
	{
		var pfRule = schedule.Rule;
		var eligibleWage = basic;
		if (pfRule.ContributionBasis == PfContributionBasis.BasicAndDearnessAllowance)
		{
			eligibleWage += orderedRules
				.Where(x => x.LineKind == SalaryTemplateLineKind.Earning &&
				            x.SemanticType == PayrollComponentSemanticType.DearnessAllowance)
				.Sum(x => values.GetValueOrDefault(x.Code));
		}
		var uncapped = schedule.Period?.Wages(gross, eligibleWage) ?? eligibleWage;
		eligibleWage = schedule.Period?.Contribution(gross, eligibleWage, pfRule.WageCeiling)
			?? Math.Min(eligibleWage, pfRule.WageCeiling ?? decimal.MaxValue);
		decimal? wageCeilingApplied = eligibleWage < uncapped ? eligibleWage : null;
		var amount = Math.Round(eligibleWage * pfRule.EmployeePercentage / 100m, 0, MidpointRounding.AwayFromZero);
		var employerAmount = Math.Round(eligibleWage * pfRule.EmployerPercentage / 100m, 0, MidpointRounding.AwayFromZero);
		SalaryLineCalculationDetailDto? detail = null;
		if (includeBreakdown)
			detail = new(eligibleWage, schedule.Period.HasValue ? "PF wages" : pfRule.ContributionBasis == PfContributionBasis.BasicAndDearnessAllowance
				? "basic + dearness allowance" : "basic salary", pfRule.EmployeePercentage, wageCeilingApplied,
				Treatment: "NEAREST_RUPEE");
		employerContributions.Add(new CalculatedSalaryLineDto
		{
			ComponentId = rule.ComponentId,
			Code = "EMPLOYER_PF",
			Name = "Employer Provident Fund",
			Amount = employerAmount,
			CalculationDetail = detail == null ? null : detail with { RatePercent = pfRule.EmployerPercentage },
			SemanticType = ToContractEnum(PayrollComponentSemanticType.EmployeeProvidentFund.ToString()),
			FormulaType = ToContractEnum(rule.FormulaType.ToString()),
			IsStatutory = true,
			LineSource = "SYSTEM_STATUTORY",
			Persistable = false
		});
		trace.Add($"Staff PF = {eligibleWage:0.00} x {pfRule.EmployeePercentage:0.####}% = {amount:0.00}");
		return (amount, detail);
	}

	private static EsiStatutoryCalculationResult? AddEmployeeStateInsurance(
		SalaryTemplateEsiEvaluationContext? esiContext,
		IReadOnlyList<CalculatedSalaryLineDto> earnings,
		List<CalculatedSalaryLineDto> deductions,
		List<CalculatedSalaryLineDto> employerContributions,
		List<string> trace,
		bool includeBreakdown)
	{
		if (esiContext == null) return null;

		var wageLines = earnings.Select(line => new StatutoryWageLine(
			line.ComponentId,
			line.Name,
			line.Amount,
			esiContext.ComponentTreatments.GetValueOrDefault(line.ComponentId, StatutoryWageTreatment.Unclassified), IsBasic: line.SemanticType == "BASIC"))
			.ToList();
		var esiResult = EsiStatutoryCalculator.Calculate(
			esiContext.EffectiveMonth,
			esiContext.Rule,
			esiContext.Establishment,
			esiContext.Enrollment,
			wageLines,
			esiContext.Overrides, calculationSettings: esiContext.CalculationSettings);
		if (esiResult.IsCovered && esiResult.CanCalculate)
		{
			var treatment = esiContext.Rule.RoundingPolicy == StatutoryRoundingPolicy.NextHigherRupee
				? "ROUND_UP_TO_RUPEE" : null;
			var esiDetail = includeBreakdown
				? new SalaryLineCalculationDetailDto(esiResult.StatutoryWages, "ESIC wages",
					esiResult.EmployeePercentage, Treatment: esiResult.EmployeeShareExempt ? "EMPLOYEE_SHARE_EXEMPT" : treatment)
				: null;
			deductions.Add(new CalculatedSalaryLineDto
			{
				ComponentId = esiContext.DeductionComponentId,
				Code = "EMPLOYEE_ESI",
				Name = esiContext.DeductionComponentName,
				Amount = esiResult.EmployeeContribution,
				CalculationDetail = esiDetail,
				SemanticType = "EMPLOYEE_STATE_INSURANCE",
				FormulaType = "EMPLOYEE_STATE_INSURANCE",
				IsStatutory = true,
				LineSource = "SYSTEM_STATUTORY",
				Persistable = false
			});
			employerContributions.Add(new CalculatedSalaryLineDto
			{
				ComponentId = esiContext.DeductionComponentId,
				Code = "EMPLOYER_ESI",
				Name = "Employer State Insurance (ESI)",
				Amount = esiResult.EmployerContribution,
				CalculationDetail = esiDetail == null ? null : esiDetail with
				{
					RatePercent = esiResult.EmployerPercentage,
					Treatment = treatment
				},
				SemanticType = "EMPLOYEE_STATE_INSURANCE",
				FormulaType = "EMPLOYEE_STATE_INSURANCE",
				IsStatutory = true,
				LineSource = "SYSTEM_STATUTORY",
				Persistable = false
			});
			trace.Add($"Staff ESI = {esiResult.EmployeeContribution:0.00}; employer ESI = {esiResult.EmployerContribution:0.00}");
		}

		return esiResult;
	}

	private static ProfessionalTax? ResolveProfessionalTax(decimal gross, IReadOnlyList<ProfessionalTax> slabs) =>
		slabs
			.Where(x => gross >= x.FromSalary && (!x.ToSalary.HasValue || gross <= x.ToSalary.Value))
			.OrderByDescending(x => x.EffectiveFrom)
			.ThenByDescending(x => x.Version)
			.FirstOrDefault();
}
