using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Employees;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.Templates;

public partial class SalaryTemplateCalculationService
{
	private SalaryTemplateCalculationDto BuildCalculationResponse(
		Guid templateId, Guid versionId, int versionNumber, CalculateSalaryTemplateRequestDto input,
		DateTime effectiveMonth, SalaryInputBasis basis, CompensationProtectionPolicy protectionPolicy,
		SalaryTemplateEvaluation evaluation, decimal protectedAmount, decimal achievedTarget, bool applicationVariance,
		ProvidentFund? pfRule, PfEligibilityDecision pfEligibility, EsiPolicyResolution? esiPolicy, SalaryTemplateEsiResolution esiResolution,
		IReadOnlyList<SalaryTemplateRule> rules, IReadOnlyList<ProfessionalTax> applicableTaxSlabs,
		IReadOnlyList<ProfessionalTax> professionalTaxSlabs, bool cessationMonth)
	{
		var esiResult = evaluation.EmployeeStateInsurance;
		var issueCodes = esiResult?.IssueCodes.ToList() ?? [];

		var response = new SalaryTemplateCalculationDto
		{
			StatutoryApplication = evaluation.StatutoryApplication,
			PfEnrollment = input.PfEnrollment,
			EsiManagementMode = input.EsiManagementMode, EsiPolicyId = input.EsiPolicyId, EsiExternalReason = input.EsiExternalReason,
			PfEligibility = pfEligibility,
			TemplateId = templateId,
			TemplateVersionId = versionId,
			TemplateVersion = versionNumber,
			SalaryBasis = ToContractEnum(basis.ToString()),
			ProtectionPolicy = ToContractEnum(protectionPolicy.ToString()),
			QuotedMonthlyAmount = input.MonthlyAmount,
			EffectiveMonth = effectiveMonth,
			GrossSalary = evaluation.Gross,
			BasicSalary = evaluation.Basic,
			TotalDeductions = evaluation.TotalDeductions,
			NetSalary = evaluation.Net,
			EmployerContributionTotal = evaluation.EmployerContributionTotal,
			EmployerCost = evaluation.EmployerCost,
			ProtectedMonthlyAmount = protectedAmount,
			TargetResult = new SalaryTemplateTargetResultDto
			{
				Requested = input.MonthlyAmount,
				Achieved = achievedTarget,
				Difference = achievedTarget - input.MonthlyAmount,
				IsExplainedByEnrollment = applicationVariance,
				IsExact = Math.Abs(achievedTarget - input.MonthlyAmount) <= 0.01m
			},
			EmployeeStateInsurance = new SalaryTemplateEsiPreviewDto
			{
				ConfigurationId = esiResolution.ConfigurationId, PolicyId = esiPolicy?.Policy.Id, PolicyName = esiPolicy?.Policy.Name, ManagementMode = input.EsiManagementMode,
				EligibilityWages = esiResult?.EligibilityWages ?? 0m,
				EmployeePercentage = esiResult?.EmployeePercentage ?? 0m,
				EmployerPercentage = esiResult?.EmployerPercentage ?? 0m,
				CalculationSettings = esiResolution.Context?.CalculationSettings ?? new(),
				IsConfigured = esiResolution.Context != null,
				IsCovered = esiResult?.IsCovered ?? false,
				CanCalculate = esiResult?.CanCalculate ?? esiResolution.Warnings.Count == 0,
				RegistrationPending = esiResolution.RegistrationPending,
				CoverageDecision = input.EsiManagementMode == EsiManagement.External ? "EXTERNALLY_MANAGED" : esiResult?.CoverageDecision,
				StatutoryWages = esiResult?.StatutoryWages ?? 0m,
				WageCeiling = esiResult?.WageCeiling ?? 0m,
				EmployeeContribution = esiResult?.EmployeeContribution ?? 0m,
				EmployerContribution = esiResult?.EmployerContribution ?? 0m,
				GovernmentContribution = esiResult?.GovernmentContribution ?? 0m,
				RuleId = esiPolicy?.Rule.Id,
				RuleVersion = esiPolicy?.Rule.Version,
				UnclassifiedEarnings = esiResult?.UnclassifiedEarnings.Select(x => new SalaryTemplateUnclassifiedEarningDto
					{ ComponentId = x.ComponentId, Name = x.Name }).ToList() ?? [],
				IssueCodes = issueCodes.Concat(esiResolution.Warnings).Distinct().ToList()
			},
			Earnings = evaluation.Earnings,
			Deductions = evaluation.Deductions,
			EmployerContributions = evaluation.EmployerContributions,
			FormulaTrace = evaluation.Trace,
			Warnings = esiResolution.Warnings.Concat(applicationVariance ? new[] { "STATUTORY_APPLICATION_COST_VARIANCE" } : []).Concat(issueCodes).Concat(evaluation.StatutoryApplication?.Warnings ?? []).Distinct().ToList(),
			PfRuleId = pfRule?.Id,
			PfRuleVersion = pfRule?.Version,
			ProfessionalTaxProfile = input.StatutoryProfile,
			GeneratedAt = clock.Now
		};
		var ptIncluded = rules.Any(x => x.FormulaType == SalaryTemplateFormulaType.ProfessionalTax);
		var ptSlab = applicableTaxSlabs.Where(x => evaluation.Gross >= x.FromSalary && (!x.ToSalary.HasValue || evaluation.Gross <= x.ToSalary)).OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.Version).FirstOrDefault();
		var cessationExemption = cessationMonth && ptSlab == null && professionalTaxSlabs.Any(x =>
			!x.DeductInCessationMonth && evaluation.Gross >= x.FromSalary && (!x.ToSalary.HasValue || evaluation.Gross <= x.ToSalary));
		if (ptIncluded && ptSlab == null && !cessationExemption)
			throw new Volo.Abp.BusinessException("HR:Payroll:ProfessionalTaxRuleNotEffective")
				.WithData("jurisdictionCode", input.StatutoryProfile);
		response.StatutorySummary = [SalaryStatutorySummary.Pf(evaluation.StatutoryApplication?.ProvidentFund, pfEligibility, pfRule),
			SalaryStatutorySummary.Esi(esiResult, evaluation.StatutoryApplication?.EmployeeStateInsurance, esiResolution.IsEnabled),
			SalaryStatutorySummary.ProfessionalTax(ptIncluded, ptSlab, cessationExemption)];
		response.StatutorySummary[1].RuleId = response.EmployeeStateInsurance.RuleId;
		if (input.EsiManagementMode == EsiManagement.External)
			response.StatutorySummary[1] = SalaryStatutorySummary.ExternalEsi(input.EsiExternalReason);
		response.StatutorySummary[1].RuleVersion = response.EmployeeStateInsurance.RuleVersion;
		return response;
	}
}
