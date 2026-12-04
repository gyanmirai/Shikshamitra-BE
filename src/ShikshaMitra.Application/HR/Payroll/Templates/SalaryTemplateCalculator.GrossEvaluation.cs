using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.Templates;

internal static partial class SalaryTemplateCalculator
{
	private static SalaryTemplateEvaluation EvaluateGross(
		decimal gross,
		IReadOnlyList<SalaryTemplateRule> rules,
		IReadOnlyDictionary<Guid, SalaryTemplateComponent> components,
		ProvidentFund? pfRule,
		IReadOnlyList<ProfessionalTax> professionalTaxSlabs,
		decimal? forcedProfessionalTax = null,
		SalaryTemplateEsiEvaluationContext? esiContext = null,
		bool allowUnallocated = false)
	{
		var values = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
		var earnings = new List<CalculatedSalaryLineDto>();
		var deductions = new List<CalculatedSalaryLineDto>();
		var employerContributions = new List<CalculatedSalaryLineDto>();
		var trace = new List<string>();
		var orderedRules = rules.OrderBy(x => x.DisplayOrder).ToList();
		var basicRule = orderedRules.Single(x => x.LineKind == SalaryTemplateLineKind.Earning && x.SemanticType == PayrollComponentSemanticType.Basic);

		var earningRules = orderedRules.Where(x => x.LineKind == SalaryTemplateLineKind.Earning).ToList();
		var finalized = GrossEarningAllocation.Calculate(gross, earningRules.Select(rule => new GrossEarningRule(
			rule.ComponentId, rule.SemanticType == PayrollComponentSemanticType.Basic, rule.FormulaType, rule.Value,
			rule.BasisCode == null ? null : rules.Single(x => x.Code.Equals(rule.BasisCode, StringComparison.OrdinalIgnoreCase)).ComponentId)).ToList(),
			allowUnallocatedProbe: allowUnallocated);
		foreach (var rule in earningRules)
		{
			var amount = finalized[rule.ComponentId];
			values[rule.Code] = amount;
			earnings.Add(ToLine(rule, components, amount));
			trace.Add($"{GetName(rule, components)} = {Describe(rule, amount)}");
		}
		var basic = values[basicRule.Code];

		foreach (var rule in orderedRules.Where(x => x.LineKind == SalaryTemplateLineKind.Deduction))
		{
			decimal amount;
			Guid? statutoryRuleId = null;
			switch (rule.FormulaType)
			{
				case SalaryTemplateFormulaType.EmployeeProvidentFund:
					if (pfRule == null)
					{
						continue;
					}

					var eligibleWage = basic;
					if (pfRule.ContributionBasis == PfContributionBasis.BasicAndDearnessAllowance)
					{
						eligibleWage += orderedRules
							.Where(x => x.LineKind == SalaryTemplateLineKind.Earning &&
							            x.SemanticType == PayrollComponentSemanticType.DearnessAllowance)
							.Sum(x => values.GetValueOrDefault(x.Code));
					}
					if (pfRule.WageCeiling.HasValue)
					{
						eligibleWage = Math.Min(eligibleWage, pfRule.WageCeiling.Value);
					}
					amount = Math.Round(eligibleWage * pfRule.EmployeePercentage / 100m, 0, MidpointRounding.AwayFromZero);
					var employerAmount = Math.Round(eligibleWage * pfRule.EmployerPercentage / 100m, 0, MidpointRounding.AwayFromZero);
					statutoryRuleId = pfRule.Id;
					employerContributions.Add(new CalculatedSalaryLineDto
					{
						ComponentId = rule.ComponentId,
						Code = "EMPLOYER_PF",
						Name = "Employer Provident Fund",
						Amount = employerAmount,
						SemanticType = ToContractEnum(PayrollComponentSemanticType.EmployeeProvidentFund.ToString()),
						FormulaType = ToContractEnum(rule.FormulaType.ToString()),
						IsStatutory = true,
						LineSource = "SYSTEM_STATUTORY",
						Persistable = false
					});
					trace.Add($"Staff PF = {eligibleWage:0.00} x {pfRule.EmployeePercentage:0.####}% = {amount:0.00}");
					break;
				case SalaryTemplateFormulaType.ProfessionalTax:
					amount = forcedProfessionalTax ?? ResolveProfessionalTax(gross, professionalTaxSlabs);
					trace.Add($"Professional Tax for gross {gross:0.00} = {amount:0.00}");
					break;
				default:
					amount = CalculateOrdinaryAmount(rule, gross, basic, values);
					trace.Add($"{GetName(rule, components)} = {Describe(rule, amount)}");
					break;
			}

			var line = ToLine(rule, components, amount);
			line.IsStatutory = rule.FormulaType is SalaryTemplateFormulaType.EmployeeProvidentFund or SalaryTemplateFormulaType.ProfessionalTax;
			if (line.IsStatutory)
			{
				line.LineSource = "SYSTEM_STATUTORY";
				line.Persistable = false;
			}
			deductions.Add(line);
			values[rule.Code] = amount;
		}

		EsiStatutoryCalculationResult? esiResult = null;
		if (esiContext != null)
		{
			var wageLines = earnings.Select(line => new StatutoryWageLine(
				line.ComponentId,
				line.Name,
				line.Amount,
				esiContext.ComponentTreatments.GetValueOrDefault(line.ComponentId, StatutoryWageTreatment.Unclassified), IsBasic: line.SemanticType == "BASIC"))
				.ToList();
			esiResult = EsiStatutoryCalculator.Calculate(
				esiContext.EffectiveMonth,
				esiContext.Rule,
				esiContext.Establishment,
				esiContext.Enrollment,
				wageLines,
				esiContext.Overrides, calculationSettings: esiContext.CalculationSettings);
			if (esiResult.IsCovered && esiResult.CanCalculate)
			{
				deductions.Add(new CalculatedSalaryLineDto
				{
					ComponentId = esiContext.DeductionComponentId,
					Code = "EMPLOYEE_ESI",
					Name = esiContext.DeductionComponentName,
					Amount = esiResult.EmployeeContribution,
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
					SemanticType = "EMPLOYEE_STATE_INSURANCE",
					FormulaType = "EMPLOYEE_STATE_INSURANCE",
					IsStatutory = true,
					LineSource = "SYSTEM_STATUTORY",
					Persistable = false
				});
				trace.Add($"Staff ESI = {esiResult.EmployeeContribution:0.00}; employer ESI = {esiResult.EmployerContribution:0.00}");
			}
		}

		foreach (var line in earnings.Concat(deductions))
		{
			var sourceRule = rules.FirstOrDefault(x => x.ComponentId == line.ComponentId);
			if (sourceRule?.BasisCode != null)
				line.BasisComponentId = rules.First(x => x.Code.Equals(sourceRule.BasisCode, StringComparison.OrdinalIgnoreCase)).ComponentId;
		}

		var totalDeductions = Round(deductions.Sum(x => x.Amount));
		var displayOrderByCode = rules.ToDictionary(x => x.Code, x => x.DisplayOrder, StringComparer.OrdinalIgnoreCase);
		return new SalaryTemplateEvaluation(
			gross,
			basic,
			totalDeductions,
			Round(gross - totalDeductions),
			Round(employerContributions.Sum(x => x.Amount)),
			earnings.OrderBy(x => displayOrderByCode.GetValueOrDefault(x.Code, int.MaxValue)).ToList(),
			deductions.OrderBy(x => displayOrderByCode.GetValueOrDefault(x.Code, int.MaxValue)).ToList(),
			employerContributions,
			trace,
			esiResult);
	}

	private static decimal CalculateOrdinaryAmount(
		SalaryTemplateRule rule,
		decimal gross,
		decimal basic,
		IReadOnlyDictionary<string, decimal> values) => rule.FormulaType switch
	{
		SalaryTemplateFormulaType.PercentageOfGross => Round(gross * (rule.Value ?? 0m) / 100m),
		SalaryTemplateFormulaType.PercentageOfBasic => Round(basic * (rule.Value ?? 0m) / 100m),
		SalaryTemplateFormulaType.PercentageOfComponent => Round(values.GetValueOrDefault(rule.BasisCode ?? string.Empty) * (rule.Value ?? 0m) / 100m),
		SalaryTemplateFormulaType.FixedAmount => Round(rule.Value ?? 0m),
		_ => 0m
	};

	private static decimal ResolveProfessionalTax(decimal gross, IReadOnlyList<ProfessionalTax> slabs) =>
		slabs
			.Where(x => gross >= x.FromSalary && (!x.ToSalary.HasValue || gross <= x.ToSalary.Value))
			.OrderByDescending(x => x.EffectiveFrom)
			.ThenByDescending(x => x.Version)
			.Select(x => x.TaxAmount)
			.FirstOrDefault();
}
