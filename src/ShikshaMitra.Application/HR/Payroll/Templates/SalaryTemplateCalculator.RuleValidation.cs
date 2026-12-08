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
	public static void ValidateRules(IReadOnlyList<SalaryTemplateRule> rules)
	{
		ValidateDraftRules(rules);

		if (rules.Count == 0)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateRulesRequired");
		}

		if (rules.Count(x => x.LineKind == SalaryTemplateLineKind.Earning && x.SemanticType == PayrollComponentSemanticType.Basic) != 1)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateRequiresOneBasic");
		}

		var basicRule = rules.Single(x =>
			x.LineKind == SalaryTemplateLineKind.Earning &&
			x.SemanticType == PayrollComponentSemanticType.Basic);
		if (rules.Any(x =>
			x.FormulaType == SalaryTemplateFormulaType.PercentageOfBasic &&
			basicRule.DisplayOrder >= x.DisplayOrder))
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateBasicMustPrecedeDependent");
		}
	}

	public static void ValidateDraftRules(IReadOnlyList<SalaryTemplateRule> rules)
	{
		if (rules.Count == 0)
		{
			return;
		}

		var normalizedCodes = rules.Select(x => x.Code.Trim().ToUpperInvariant()).ToList();
		if (normalizedCodes.Distinct().Count() != rules.Count)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateDuplicateCode");
		}
		if (rules.Select(x => x.ComponentId).Distinct().Count() != rules.Count)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateDuplicateComponent");
		}
		if (rules.Select(x => x.DisplayOrder).Distinct().Count() != rules.Count)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateDuplicateDisplayOrder");
		}

		if (rules.Count(x => x.LineKind == SalaryTemplateLineKind.Earning && x.SemanticType == PayrollComponentSemanticType.Basic) > 1)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateRequiresOneBasic");
		}

		if (rules.Count(x => x.LineKind == SalaryTemplateLineKind.Earning &&
		                     x.FormulaType == SalaryTemplateFormulaType.RemainderOfGross) > 1 ||
		    rules.Count(x => x.SemanticType == PayrollComponentSemanticType.BalancingEarning) > 1)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateRequiresOneRemainder");
		}

		if (rules.Count(x => x.FormulaType == SalaryTemplateFormulaType.EmployeeProvidentFund) > 1 ||
		    rules.Count(x => x.FormulaType == SalaryTemplateFormulaType.ProfessionalTax) > 1)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateDuplicateStatutoryLine");
		}

		var codes = normalizedCodes.ToHashSet();
		var rulesByCode = rules.ToDictionary(x => x.Code.Trim(), StringComparer.OrdinalIgnoreCase);
		var basicRule = rules.SingleOrDefault(x => x.LineKind == SalaryTemplateLineKind.Earning && x.SemanticType == PayrollComponentSemanticType.Basic);
		foreach (var rule in rules)
		{
			if (rule.ComponentId == Guid.Empty || rule.DisplayOrder < 0)
			{
				throw new BusinessException("HR:Payroll:SalaryTemplateInvalidRule").WithData("code", rule.Code);
			}

			EnsureCompatibleRule(rule);

			if (rule.FormulaType is SalaryTemplateFormulaType.PercentageOfGross or
			    SalaryTemplateFormulaType.PercentageOfBasic or SalaryTemplateFormulaType.PercentageOfComponent)
			{
				if (rule.Value is null or < 0m or > 100m)
				{
					throw new BusinessException("HR:Payroll:SalaryTemplateInvalidPercentage").WithData("code", rule.Code);
				}
			}
			else if (rule.FormulaType == SalaryTemplateFormulaType.FixedAmount && rule.Value is null or < 0m)
			{
				throw new BusinessException("HR:Payroll:SalaryTemplateInvalidAmount").WithData("code", rule.Code);
			}

			if (rule.FormulaType == SalaryTemplateFormulaType.PercentageOfComponent &&
			    (string.IsNullOrWhiteSpace(rule.BasisCode) || !codes.Contains(rule.BasisCode.Trim().ToUpperInvariant())))
			{
				throw new BusinessException("HR:Payroll:SalaryTemplateInvalidBasis").WithData("code", rule.Code);
			}

			if (rule.FormulaType == SalaryTemplateFormulaType.PercentageOfComponent &&
			    rulesByCode[rule.BasisCode!.Trim()].LineKind != SalaryTemplateLineKind.Earning)
			{
				throw new BusinessException("HR:Payroll:SalaryTemplateInvalidBasis").WithData("code", rule.Code);
			}

			// Remainder already depends on every other earning, so this edge closes a cycle.
			if (rule.LineKind == SalaryTemplateLineKind.Earning &&
				rule.FormulaType == SalaryTemplateFormulaType.PercentageOfComponent &&
				rulesByCode[rule.BasisCode!.Trim()].FormulaType == SalaryTemplateFormulaType.RemainderOfGross)
			{
				throw new BusinessException("HR:Payroll:SalaryTemplateDependencyCycle").WithData("code", rule.Code);
			}

			if (rule.FormulaType == SalaryTemplateFormulaType.PercentageOfComponent &&
			    rulesByCode[rule.BasisCode!.Trim()].DisplayOrder >= rule.DisplayOrder)
			{
				throw new BusinessException("HR:Payroll:SalaryTemplateBasisMustPrecedeDependent")
					.WithData("code", rule.Code)
					.WithData("basisCode", rule.BasisCode);
			}

			if (rule.FormulaType == SalaryTemplateFormulaType.PercentageOfBasic &&
			    basicRule != null &&
			    basicRule.DisplayOrder >= rule.DisplayOrder)
			{
				throw new BusinessException("HR:Payroll:SalaryTemplateBasicMustPrecedeDependent")
					.WithData("code", rule.Code);
			}
		}

		EnsureAcyclic(rules);
	}

	private static void EnsureCompatibleRule(SalaryTemplateRule rule)
	{
		var statutoryFormula = rule.FormulaType is SalaryTemplateFormulaType.EmployeeProvidentFund or
			SalaryTemplateFormulaType.ProfessionalTax;
		if (rule.SemanticType == PayrollComponentSemanticType.Basic &&
		    rule.FormulaType is not (SalaryTemplateFormulaType.PercentageOfGross or SalaryTemplateFormulaType.FixedAmount))
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateSemanticFormulaMismatch").WithData("code", rule.Code);
		}
		if (rule.LineKind == SalaryTemplateLineKind.Earning && statutoryFormula)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateFormulaLineKindMismatch").WithData("code", rule.Code);
		}
		if (rule.LineKind == SalaryTemplateLineKind.Deduction && rule.FormulaType == SalaryTemplateFormulaType.RemainderOfGross)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateFormulaLineKindMismatch").WithData("code", rule.Code);
		}

		var semanticMatchesFormula = rule.SemanticType switch
		{
			PayrollComponentSemanticType.EmployeeProvidentFund =>
				rule.LineKind == SalaryTemplateLineKind.Deduction && rule.FormulaType == SalaryTemplateFormulaType.EmployeeProvidentFund,
			PayrollComponentSemanticType.ProfessionalTax =>
				rule.LineKind == SalaryTemplateLineKind.Deduction && rule.FormulaType == SalaryTemplateFormulaType.ProfessionalTax,
			PayrollComponentSemanticType.BalancingEarning =>
				rule.LineKind == SalaryTemplateLineKind.Earning && rule.FormulaType == SalaryTemplateFormulaType.RemainderOfGross,
			PayrollComponentSemanticType.Basic or PayrollComponentSemanticType.DearnessAllowance =>
				rule.LineKind == SalaryTemplateLineKind.Earning && !statutoryFormula && rule.FormulaType != SalaryTemplateFormulaType.RemainderOfGross,
			_ => !statutoryFormula && rule.FormulaType != SalaryTemplateFormulaType.RemainderOfGross
		};
		if (!semanticMatchesFormula)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateSemanticFormulaMismatch").WithData("code", rule.Code);
		}
	}

	private static void EnsureAcyclic(IReadOnlyList<SalaryTemplateRule> rules)
	{
		var dependencies = rules
			.Where(x => x.FormulaType == SalaryTemplateFormulaType.PercentageOfComponent)
			.ToDictionary(x => x.Code, x => x.BasisCode!, StringComparer.OrdinalIgnoreCase);
		foreach (var code in dependencies.Keys)
		{
			var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var current = code;
			while (dependencies.TryGetValue(current, out var next))
			{
				if (!visited.Add(current))
				{
					throw new BusinessException("HR:Payroll:SalaryTemplateDependencyCycle").WithData("code", code);
				}

				current = next;
			}
		}
	}
}
