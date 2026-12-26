using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Services;

namespace ShikshaMitra.HR.Payroll.Templates;

internal static partial class SalaryTemplateCalculator
{
	private static SalaryTemplateEvaluation EvaluateGross(
		decimal gross,
		IReadOnlyList<SalaryTemplateRule> rules,
		IReadOnlyDictionary<Guid, SalaryTemplateComponent> components,
		TemplatePfRule? pfRule,
		IReadOnlyList<ProfessionalTax> professionalTaxSlabs,
		SalaryTemplateEsiEvaluationContext? esiContext = null,
		bool allowUnallocated = false,
		bool includeBreakdown = false)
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
			out var unrounded,
			allowUnallocatedProbe: allowUnallocated);
		foreach (var rule in earningRules)
		{
			var amount = finalized[rule.ComponentId];
			values[rule.Code] = amount;
			var line = ToLine(rule, components, amount);
			if (includeBreakdown)
			{
				line.CalculationDetail = rule.FormulaType == SalaryTemplateFormulaType.RemainderOfGross
					? new(gross, Treatment: "GROSS_REMAINDER")
					: DescribeOrdinaryBasis(rule, gross, basicRule, orderedRules, components, basis => unrounded[basis.ComponentId]);
				if (line.CalculationDetail is { RatePercent: not null, BasisAmount: { } basis } detail &&
				    (Round(basis) != basis || Round(unrounded[rule.ComponentId]) != amount))
					line.CalculationDetail = detail with { Treatment = "EARNINGS_ALLOCATION" };
			}
			earnings.Add(line);
			trace.Add($"{GetName(rule, components)} = {Describe(rule, amount)}");
		}
		var basic = values[basicRule.Code];

		foreach (var rule in orderedRules.Where(x => x.LineKind == SalaryTemplateLineKind.Deduction))
		{
			decimal amount;
			SalaryLineCalculationDetailDto? detail = null;
			switch (rule.FormulaType)
			{
				case SalaryTemplateFormulaType.EmployeeProvidentFund:
					if (pfRule == null)
					{
						continue;
					}

					(amount, detail) = AddProvidentFund(
						rule, pfRule, gross, basic, orderedRules, values, employerContributions, trace, includeBreakdown);
					break;
				case SalaryTemplateFormulaType.ProfessionalTax:
					var slab = ProfessionalTaxRanges.Find(professionalTaxSlabs, gross);
					amount = slab?.TaxAmount ?? 0m;
					if (includeBreakdown)
						detail = new(gross, SlabFrom: slab?.FromSalary, SlabTo: slab?.ToSalary);
					trace.Add($"Professional Tax for gross {gross:0.00} = {amount:0.00}");
					break;
				default:
					amount = CalculateOrdinaryAmount(rule, gross, basic, values);
					if (includeBreakdown)
						detail = DescribeOrdinaryBasis(rule, gross, basicRule, orderedRules, components, basis => values.GetValueOrDefault(basis.Code));
					trace.Add($"{GetName(rule, components)} = {Describe(rule, amount)}");
					break;
			}

			var line = ToLine(rule, components, amount);
			line.CalculationDetail = detail;
			line.IsStatutory = rule.FormulaType is SalaryTemplateFormulaType.EmployeeProvidentFund or SalaryTemplateFormulaType.ProfessionalTax;
			if (line.IsStatutory)
			{
				line.LineSource = "SYSTEM_STATUTORY";
				line.Persistable = false;
			}
			deductions.Add(line);
			values[rule.Code] = amount;
		}

		var esiResult = AddEmployeeStateInsurance(
			esiContext, earnings, deductions, employerContributions, trace, includeBreakdown);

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

	private static SalaryLineCalculationDetailDto? DescribeOrdinaryBasis(
		SalaryTemplateRule rule, decimal gross, SalaryTemplateRule basicRule, IReadOnlyList<SalaryTemplateRule> rules,
		IReadOnlyDictionary<Guid, SalaryTemplateComponent> components, Func<SalaryTemplateRule, decimal> getBasis)
	{
		if (rule.FormulaType == SalaryTemplateFormulaType.PercentageOfGross)
			return new(gross, "gross salary", rule.Value);
		var basis = rule.FormulaType switch
		{
			SalaryTemplateFormulaType.PercentageOfBasic => basicRule,
			SalaryTemplateFormulaType.PercentageOfComponent => rules.Single(x => x.Code.Equals(rule.BasisCode, StringComparison.OrdinalIgnoreCase)),
			_ => null
		};
		return basis == null ? null : new(getBasis(basis), GetName(basis, components), rule.Value);
	}
}
