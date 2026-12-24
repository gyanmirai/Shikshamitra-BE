using System;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.Templates;

public partial class SalaryTemplateCalculationService
{
	private async Task<ProvidentFund?> ResolvePfRuleAsync(CalculateSalaryTemplateRequestDto input,
		DateTime effectiveMonth, bool pfHandledExternally, bool pfApplicable, SavedRevision? matchingRevision)
	{
		var effectivePfRuleId = input.PfRuleId ?? matchingRevision?.PfRuleId;
		var pfRule = !pfHandledExternally && (pfApplicable || matchingRevision != null) && effectivePfRuleId.HasValue
			? await providentFundRepository.FindAsync(effectivePfRuleId.Value)
			: null;
		if (pfApplicable && pfRule == null)
		{
			throw new BusinessException("HR:Payroll:PfRuleNotFound")
				.WithData("pfRuleId", input.PfRuleId?.ToString() ?? "missing");
		}
		if (pfRule != null && !pfRule.IsAvailableOn(effectiveMonth))
		{
			throw new BusinessException("HR:Payroll:PfRuleNotEffective").WithData("pfRuleId", pfRule.Id);
		}
		return pfRule;
	}

	private async Task<PayrollStatutoryProfile?> ResolveApplicationProfileAsync(
		CalculateSalaryTemplateRequestDto input, DateTime effectiveMonth, SavedRevision? savedRevision)
	{
		var applicationProfile = input.EmployeeId is { } id
			? await profileResolver.ResolveForPreviewAsync(id, effectiveMonth, savedRevision == null || savedRevision.PfRuleId.HasValue)
			: null;
		if (input.StatutoryProfileOverride != null)
		{
			if (input.EmployeeId.HasValue)
				applicationProfile = await profileService.ValidateDraftAsync(input.EmployeeId.Value, effectiveMonth, input.StatutoryProfileOverride,
					input.StatutoryProfileConcurrencyStamp, input.StatutoryProfileUpdatePf, input.StatutoryProfileUpdateEsic);
			else
			{
				// An unsaved onboarding draft has no stored profile to merge or concurrency-check.
				// Partial updates and persisted-profile references still require an employee.
				if (!input.StatutoryProfileUpdatePf || !input.StatutoryProfileUpdateEsic ||
					input.StatutoryProfileConcurrencyStamp != null || input.StatutoryProfileOverride.VersionId.HasValue)
					throw new BusinessException("HR:Payroll:StatutoryProfileEmployeeRequired");
				EmployeeStatutoryProfileVersion.Validate(input.StatutoryProfileOverride);
				applicationProfile = input.StatutoryProfileOverride with { EffectiveMonth = effectiveMonth };
			}
		}
		if (input.EsiManagementMode == EsiManagement.External && applicationProfile != null)
			applicationProfile = applicationProfile with { ApplyEsic = false, EsicDisabledReason = input.EsiExternalReason?.Trim() };
		return applicationProfile;
	}

	private static SalaryTemplateEvaluation ApplyPfEvidence(SalaryTemplateEvaluation evaluation, PfEligibilityDecision eligibility,
		ProvidentFund? rule, decimal pfWages, Services.PfWagePeriod period)
	{
		if (evaluation.StatutoryApplication is not { } application) return evaluation;
		var wages = rule?.ContributionBasis == PfContributionBasis.BasicAndDearnessAllowance ? pfWages : evaluation.Basic;
		var evidence = application.ProvidentFund with
		{
			Eligible = eligibility.Status is "MANDATORY" or "CONTINUING_MEMBER" || application.ProvidentFund.Eligible,
			ContributionWages = rule == null ? 0m : period.Contribution(evaluation.Gross, wages, rule.WageCeiling)
		};
		return evaluation with { StatutoryApplication = application with { ProvidentFund = evidence } };
	}
}
