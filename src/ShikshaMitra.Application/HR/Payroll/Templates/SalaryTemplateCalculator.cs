using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.Templates;

internal sealed record SalaryTemplateComponent(Guid Id, string Name);

internal sealed record SalaryTemplateEsiEvaluationContext(
	DateTime EffectiveMonth,
	StatutoryRuleVersion Rule,
	StatutoryEstablishment Establishment,
	EmployeeStatutoryEnrollment? Enrollment,
	IReadOnlyDictionary<Guid, StatutoryWageTreatment> ComponentTreatments,
	IReadOnlyList<StatutoryOverride> Overrides,
	Guid DeductionComponentId,
	string DeductionComponentName) { public EsiCalculationSettings CalculationSettings { get; init; } = new(); public PayrollStatutoryProfile? PayrollProfile { get; init; } }

internal sealed record SalaryTemplateEvaluation(
	decimal Gross,
	decimal Basic,
	decimal TotalDeductions,
	decimal Net,
	decimal EmployerContributionTotal,
	List<CalculatedSalaryLineDto> Earnings,
	List<CalculatedSalaryLineDto> Deductions,
	List<CalculatedSalaryLineDto> EmployerContributions,
	List<string> Trace,
	EsiStatutoryCalculationResult? EmployeeStateInsurance)
{
	public PayrollStatutoryApplication? StatutoryApplication { get; init; }
	public decimal EmployerCost => Math.Round(Gross + EmployerContributionTotal, 2, MidpointRounding.AwayFromZero);
}

internal sealed record TemplatePfRule(ProvidentFund Rule, PfWagePeriod? Period);

internal static partial class SalaryTemplateCalculator
{
	public static SalaryTemplateEvaluation Calculate(
		SalaryInputBasis inputBasis,
		decimal monthlyAmount,
		IReadOnlyList<SalaryTemplateRule> rules,
		IReadOnlyDictionary<Guid, SalaryTemplateComponent> components,
		ProvidentFund? pfRule,
		IReadOnlyList<ProfessionalTax> professionalTaxSlabs,
		SalaryTemplateEsiEvaluationContext? esiContext = null,
		bool includeBreakdown = false, PfWagePeriod? pfPeriod = null)
	{
		ValidateRules(rules);
		monthlyAmount = Round(monthlyAmount);
		if (monthlyAmount <= 0m) throw new BusinessException("HR:Payroll:SalaryTemplateInvalidAmount");
		var schedule = pfRule == null ? null : new TemplatePfRule(pfRule, pfPeriod);
		var gross = inputBasis == SalaryInputBasis.Gross
			? Round(monthlyAmount)
			: SolveGross(inputBasis, monthlyAmount, rules, components, schedule, professionalTaxSlabs, esiContext);
		return EvaluateGross(gross, rules, components, schedule, professionalTaxSlabs,
			esiContext: esiContext, includeBreakdown: includeBreakdown);
	}

	private static CalculatedSalaryLineDto ToLine(
		SalaryTemplateRule rule,
		IReadOnlyDictionary<Guid, SalaryTemplateComponent> components,
		decimal amount) => new()
	{
		ComponentId = rule.ComponentId,
		Code = rule.Code,
		Name = GetName(rule, components),
		Amount = amount,
		SemanticType = ToContractEnum(rule.SemanticType.ToString()),
		FormulaType = ToContractEnum(rule.FormulaType.ToString()),
		FormulaValue = rule.FormulaType == SalaryTemplateFormulaType.FixedAmount && rule.Value.HasValue ? Round(rule.Value.Value) : rule.Value,
		IsStatutory = false
	};

	private static string GetName(SalaryTemplateRule rule, IReadOnlyDictionary<Guid, SalaryTemplateComponent> components) =>
		components.TryGetValue(rule.ComponentId, out var component) ? component.Name : rule.Code;

	private static string Describe(SalaryTemplateRule rule, decimal amount) => rule.FormulaType switch
	{
		SalaryTemplateFormulaType.PercentageOfGross => $"gross x {rule.Value:0.####}% = {amount:0.00}",
		SalaryTemplateFormulaType.PercentageOfBasic => $"basic x {rule.Value:0.####}% = {amount:0.00}",
		SalaryTemplateFormulaType.PercentageOfComponent => $"{rule.BasisCode} x {rule.Value:0.####}% = {amount:0.00}",
		SalaryTemplateFormulaType.FixedAmount => $"fixed {amount:0.00}",
		_ => amount.ToString("0.00")
	};

	private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

	private static string ToContractEnum(string value) =>
		string.Concat(value.Select((character, index) => index > 0 && char.IsUpper(character) ? "_" + character : character.ToString()))
			.ToUpperInvariant();
}
