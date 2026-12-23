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
	public static PayrollComputationResult Calculate(
		int presentDays,
		int halfWorkingDays,
		decimal basisDays,
		IReadOnlyList<EmployeePayrollComponent> components)
	{
		var payableDays = PayrollProrationCalculator.CalculatePayableDays(presentDays, halfWorkingDays);
		return Calculate(presentDays, halfWorkingDays, payableDays, basisDays, components);
	}

	public static PayrollComputationResult Calculate(
		int presentDays,
		int halfWorkingDays,
		decimal payableDays,
		decimal basisDays,
		IReadOnlyList<EmployeePayrollComponent> components,
		PayrollStatutoryRuleSet? statutoryRules = null,
		decimal? regularGross = null,
		bool allowUnallocatedProbe = false)
	{
		var factor = PayrollProrationCalculator.CalculateProrationFactor(basisDays, payableDays);
		var deductions = new List<PayrollComputedLineItem>();
		var statutoryIssueCodes = new List<string>();
		var fullGrossSalary = components.Where(c => c.IsEarning && !c.IsTemp).Sum(c => c.Amount);
		var rawGross = regularGross ?? fullGrossSalary * factor;
		var grossSalary = Round(rawGross);
		var calculator = new PayrollOrdinaryComponentCalculator(components, rawGross, factor, allowUnallocatedProbe);
		var earnings = calculator.CalculateEarnings();
		if (regularGross.HasValue && factor > 0m)
		{
			fullGrossSalary = Round(rawGross / factor);
			var monthly = new PayrollOrdinaryComponentCalculator(components, rawGross / factor, 1m, allowUnallocatedProbe)
				.CalculateEarnings().ToDictionary(x => x.Source.Id, x => x.Amount);
			earnings = earnings.Select(x => x with { FullMonthAmount = x.Source.IsTemp ? null : monthly[x.Source.Id] }).ToList();
		}
		var totalEarnings = earnings.Sum(x => x.Amount);
		var basicSalary = earnings.Where(x => !x.Source.IsTemp &&
			(x.Source.SemanticType == Templates.PayrollComponentSemanticType.Basic || IsBasicSalaryComponentName(x.Source.Name)))
			.Sum(x => x.Amount);

		foreach (var component in components.Where(x => !x.IsEarning &&
			x.SemanticType is not (Templates.PayrollComponentSemanticType.EmployeeProvidentFund or
				Templates.PayrollComponentSemanticType.ProfessionalTax or
				Templates.PayrollComponentSemanticType.EmployeeStateInsurance)))
		{
			var amount = calculator.Calculate(component);
			deductions.Add(new PayrollComputedLineItem(component, amount));
		}

		var employerContributions = new List<PayrollComputedEmployerContribution>();

		var pfHandledExternally = statutoryRules?.PfHandledExternally == true;
		var (pfRuleId, pfRuleVersion, pfApplication) = CalculateProvidentFund(
			components, earnings, statutoryRules, pfHandledExternally, deductions, employerContributions, statutoryIssueCodes);

		var (ptRuleId, ptRuleVersion) = CalculateProfessionalTax(components, statutoryRules, totalEarnings, deductions, statutoryIssueCodes);

		Guid? esiRuleId = null;
		int? esiRuleVersion = null;
		var esiWages = 0m;
		var esiGovernmentContribution = 0m;
		string? esiCoverageDecision = null;
		string? esiInsuranceNumber = null;
		DateTime? esiContributionPeriodStart = null;
		DateTime? esiContributionPeriodEnd = null;
		EsiStatutoryCalculationResult? esiCalculation = null;
		var esiContext = statutoryRules?.EmployeeStateInsurance;
		if (esiContext != null)
		{
			var wageLines = earnings
				.Select(x => new StatutoryWageLine(
					x.Source.ComponentId ?? x.Source.Id,
					x.Source.Name,
					x.Amount,
					x.Source.Id == esiContext.SystemOvertimeComponentId
						? StatutoryWageTreatment.SpecifiedExclusion
						: esiContext.ComponentTreatments.TryGetValue(x.Source.ComponentId ?? x.Source.Id, out var treatment)
						? treatment
						: StatutoryWageTreatment.Unclassified, x.Source.IsTemp, x.Source.SemanticType == Templates.PayrollComponentSemanticType.Basic))
				.ToList();
			var monthlyWageLines = wageLines.Select((line, index) =>
				line with
				{
					Amount = earnings[index].Source.Id == esiContext.SystemOvertimeComponentId
					? 0m : earnings[index].FullMonthAmount ?? earnings[index].Source.Amount
				}).ToList();
			var esiResult = EsiStatutoryCalculator.Calculate(
				esiContext.PayrollMonth,
				esiContext.Rule,
				esiContext.Establishment,
				esiContext.Enrollment,
				wageLines,
				esiContext.Overrides,
				coverageWageLines: monthlyWageLines, calculationSettings: esiContext.CalculationSettings, payrollProfile: statutoryRules?.StatutoryProfile);
			esiCalculation = esiResult;

			esiRuleId = esiContext.Rule.Id;
			esiRuleVersion = esiContext.Rule.Version;
			esiWages = esiResult.StatutoryWages;
			esiGovernmentContribution = esiResult.GovernmentContribution;
			esiCoverageDecision = esiResult.CoverageDecision;
			esiInsuranceNumber = statutoryRules?.StatutoryProfile is { } statutoryProfile ? statutoryProfile.EsicInsuranceNumber : esiContext.Enrollment?.InsuranceNumber;
			esiContributionPeriodStart = esiResult.ContributionPeriodStart;
			esiContributionPeriodEnd = esiResult.ContributionPeriodEnd;
			statutoryIssueCodes.AddRange(esiResult.IssueCodes);

			if (esiResult.IsCovered && esiResult.CanCalculate)
			{
				if (esiResult.EmployeeContribution > 0m)
				{
					deductions.Add(new PayrollComputedLineItem(
						esiContext.DeductionSource,
						esiResult.EmployeeContribution));
				}
				if (esiResult.EmployerContribution > 0m)
				{
					employerContributions.Add(new PayrollComputedEmployerContribution(
						"Employer State Insurance (ESI)",
						esiResult.EmployerContribution,
						esiContext.Rule.Id,
						esiContext.Rule.Version));
				}
			}
		}

		PayrollStatutoryApplication? statutoryApplication = null;
		if (statutoryRules?.StatutoryProfile is { } appliedProfile)
		{
			pfApplication ??= pfHandledExternally ? PayrollSchemeApplication.ExternalPf(appliedProfile.PfNumber) :
				PayrollSchemeApplication.Decide("PF", appliedProfile.ApplyPf, appliedProfile.PfNumber, false, 0m, 0m, appliedProfile.PfDisabledReason);
			var esiApplication = esiCalculation?.Application ?? PayrollSchemeApplication.Decide("ESI", appliedProfile.ApplyEsic, appliedProfile.EsicInsuranceNumber, false, 0m, 0m, appliedProfile.EsicDisabledReason);
			statutoryApplication = new(appliedProfile, pfApplication, esiApplication);
			statutoryIssueCodes.AddRange(statutoryApplication.Warnings);
		}
		var totalDeduction = deductions.Sum(x => x.Amount);
		var employerContributionTotal = employerContributions.Sum(x => x.Amount);

		return new PayrollComputationResult(
			presentDays,
			halfWorkingDays,
			payableDays,
			factor,
			basicSalary,
			fullGrossSalary,
			grossSalary,
			totalDeduction,
			employerContributionTotal,
			totalEarnings - totalDeduction,
			earnings,
			deductions,
			employerContributions,
			pfRuleId,
			pfRuleVersion,
			ptRuleId,
			ptRuleVersion,
			esiRuleId,
			esiRuleVersion,
			esiWages,
			esiGovernmentContribution,
			esiCoverageDecision,
			esiInsuranceNumber,
			esiContributionPeriodStart,
			esiContributionPeriodEnd,
			statutoryIssueCodes)
		{
			EsiCalculation = esiCalculation,
			StatutoryApplication = statutoryApplication,
			EsiConfigurationId = statutoryRules?.EsiConfigurationId ?? statutoryRules?.EmployeeStateInsurance?.Establishment.Id
		};
	}

	private static bool IsBasicSalaryComponentName(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return false;
		}

		return string.Equals(name, "Basic", StringComparison.OrdinalIgnoreCase)
			|| name.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase);
	}

	private static decimal Round(decimal value) =>
		Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
