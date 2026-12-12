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

public partial class SalaryTemplateCalculationService(
	IEarningComponentRepository earningComponentRepository,
	IDeductionComponentRepository deductionComponentRepository,
	IProvidentFundRepository providentFundRepository,
	IProfessionalTaxRepository professionalTaxRepository,
	IEmployeeRepository employees,
	SalaryTemplateEsiContextResolver esiContextResolver, EsiPolicyResolver esiPolicies,
	IAsyncQueryableExecuter asyncExecuter, IClock clock, PfEligibilityResolver pfEligibilityResolver, EmployeeStatutoryProfileResolver profileResolver, EmployeeStatutoryProfileAppService profileService, Volo.Abp.Domain.Repositories.IRepository<ShikshaMitra.HR.Payroll.Compensation.EmployeeCompensationRevision, Guid> revisions) : ITransientDependency
{
	internal async Task<SalaryTemplateCalculationDto> CalculateAsync(
		IReadOnlyList<SalaryTemplateRule> rules, CalculateSalaryTemplateRequestDto input,
		Guid templateId = default, Guid versionId = default, int versionNumber = 0, bool includeBreakdown = false)
	{
		if (input.PfEnrollment == null || input.PfEnrollment.Membership is not ("UNKNOWN" or "EXISTING_MEMBER" or "NOT_MEMBER") || input.PfEnrollment.ConsentReference?.Length > 1000)
			throw new BusinessException("HR:Payroll:PfDeclarationInvalid");
		SalaryTemplateCalculator.ValidateRules(rules);
		var effectiveMonth = new DateTime(input.EffectiveMonth.Year, input.EffectiveMonth.Month, 1);
		var effectiveMonthEnd = effectiveMonth.AddMonths(1).AddDays(-1);
		var pfCoverage = await pfEligibilityResolver.GetCoverageAsync(effectiveMonth);
		var pfHandledExternally = pfCoverage?.IsHandledExternally == true;
		var pfApplicable = input.PfApplicable && !pfHandledExternally;
		if (pfApplicable && !rules.Any(x => x.FormulaType == SalaryTemplateFormulaType.EmployeeProvidentFund))
			throw new BusinessException("HR:Payroll:SalaryTemplatePfFormulaRequired");
		var components = await LoadComponentsAsync(rules);
		var savedRevision = input.EmployeeId.HasValue ? (await revisions.GetListAsync(x => x.EmployeeId == input.EmployeeId && x.EffectiveMonth <= effectiveMonth && x.Status == ShikshaMitra.HR.Payroll.Compensation.CompensationRevisionStatus.Approved))
			.OrderByDescending(x => x.EffectiveMonth).ThenByDescending(x => x.RevisionNumber).FirstOrDefault() : null;
		var preserveGross = savedRevision != null && savedRevision.SalaryBasis == ParseSalaryBasis(input.SalaryBasis) &&
			savedRevision.QuotedMonthlyAmount == input.MonthlyAmount && savedRevision.EsiManagementMode == input.EsiManagementMode && savedRevision.EsiPolicyId == input.EsiPolicyId && savedRevision.SourceSalaryTemplateVersionId == versionId &&
			System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(savedRevision.OverridesJson), System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(input.Overrides)));
		var effectivePfRuleId = input.PfRuleId ?? (preserveGross ? savedRevision?.PfRuleId : null);
		var pfRule = !pfHandledExternally && (pfApplicable || preserveGross) && effectivePfRuleId.HasValue
			? await providentFundRepository.FindAsync(effectivePfRuleId.Value)
			: null;
		if (pfApplicable && pfRule == null)
		{
			throw new BusinessException("HR:Payroll:PfRuleNotFound")
				.WithData("pfRuleId", input.PfRuleId?.ToString() ?? "missing");
		}
		if (pfRule != null && (!pfRule.IsActive || pfRule.EffectiveFrom > effectiveMonthEnd || pfRule.EffectiveTo < effectiveMonth))
		{
			throw new BusinessException("HR:Payroll:PfRuleNotEffective").WithData("pfRuleId", pfRule.Id);
		}

		var professionalTaxSlabs = await asyncExecuter.ToListAsync(
			(await professionalTaxRepository.GetQueryableAsync()).Where(x =>
				x.IsActive && x.JurisdictionCode == input.StatutoryProfile && x.EffectiveFrom <= effectiveMonthEnd &&
				(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= effectiveMonth)));
		if (rules.Any(x => x.FormulaType == SalaryTemplateFormulaType.ProfessionalTax) && professionalTaxSlabs.Count == 0)
		{
			throw new BusinessException("HR:Payroll:ProfessionalTaxRuleNotEffective")
				.WithData("effectiveMonth", effectiveMonth.ToString("yyyy-MM"));
		}
		var cessationMonth = input.EmployeeId.HasValue && EmployeeLifecycleEligibility.IsEmploymentCessationMonth(
			await employees.GetAsync(input.EmployeeId.Value), effectiveMonth.Year, effectiveMonth.Month);
		var applicableTaxSlabs = professionalTaxSlabs.Where(x => !cessationMonth || x.DeductInCessationMonth).ToList();

		var basis = ParseSalaryBasis(input.SalaryBasis);
		var protectionPolicy = ParseProtectionPolicy(input.ProtectionPolicy);
		EsiManagement.Validate(input.EsiManagementMode, input.EsiPolicyId, input.EsiExternalReason);
		var esiPolicy = input.EsiManagementMode == EsiManagement.InPlatform
			? await esiPolicies.ResolveAsync(input.EsiPolicyId, effectiveMonth, savedRevision?.EsiPolicyId == input.EsiPolicyId) : null;
		if (preserveGross && esiPolicy != null && RunPayroll.PayrollEsiPolicyCompensationRecalculator.HasPolicyVersionChange(savedRevision!, esiPolicy.Rule.Id))
			preserveGross = false;
		var esiResolution = input.EsiManagementMode == EsiManagement.External
			? new SalaryTemplateEsiResolution(null, [], false, null)
			: await esiContextResolver.ResolveAsync(effectiveMonth, input.StatutoryProfile, input.EmployeeId, input.EsiPolicyId, savedRevision?.EsiPolicyId == input.EsiPolicyId);
		PayrollStatutoryProfile? applicationProfile = input.EmployeeId.HasValue ? await profileResolver.ResolveAsync(input.EmployeeId.Value, effectiveMonth) : null;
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
		var resolvedGross = preserveGross ? savedRevision!.GrossSalary : basis == SalaryInputBasis.Gross ? input.MonthlyAmount :
			SalaryTemplateCalculator.Calculate(basis, input.MonthlyAmount, rules, components,
				applicationProfile == null || applicationProfile.ApplyPf ? pfRule : null,
				applicableTaxSlabs,
				applicationProfile == null || applicationProfile.ApplyEsic ? esiResolution.Context : null).Gross;
		var evaluation = SalaryTemplateCalculator.Calculate(SalaryInputBasis.Gross, resolvedGross, rules, components, pfRule,
			applicableTaxSlabs, esiResolution.Context, includeBreakdown);
		if (applicationProfile != null)
			evaluation = SalaryTemplateStatutoryApplication.Apply(evaluation, applicationProfile, pfRule != null, pfHandledExternally);
		var pfWages = evaluation.Earnings.Where(x => x.SemanticType is "BASIC" or "DEARNESS_ALLOWANCE").Sum(x => x.Amount);
		var pfEligibility = await pfEligibilityResolver.ResolveAsync(input.EmployeeId, effectiveMonthEnd, evaluation.Gross, pfWages,
			input.PfEnrollment, pfApplicable, pfCoverage);
		if (applicationProfile is { ApplyPf: false } && pfEligibility.IssueCode is "PF_ENROLLMENT_REQUIRED" or "PF_MEMBERSHIP_REVIEW_REQUIRED")
			pfEligibility = pfEligibility with { CanSave = true };
		if (evaluation.StatutoryApplication is { } application)
			evaluation = evaluation with { StatutoryApplication = application with { ProvidentFund = application.ProvidentFund with
				{ Eligible = pfEligibility.Status is "MANDATORY" or "CONTINUING_MEMBER" || application.ProvidentFund.Eligible, ContributionWages = pfRule == null ? 0m : Math.Min(pfRule.ContributionBasis == PfContributionBasis.BasicAndDearnessAllowance ? pfWages : evaluation.Basic, pfRule.WageCeiling ?? decimal.MaxValue) } } };
		if (!pfHandledExternally && applicationProfile is { ApplyPf: true } && pfEligibility.Status != "NOT_APPLICABLE")
		{
			if (pfRule == null) throw new BusinessException("HR:Payroll:PfRuleNotFound");
			if (!rules.Any(x => x.FormulaType == SalaryTemplateFormulaType.EmployeeProvidentFund))
				throw new BusinessException("HR:Payroll:SalaryTemplatePfFormulaRequired");
		}
		MarkCustomizedLines(evaluation.Earnings, input.Overrides);
		MarkCustomizedLines(evaluation.Deductions, input.Overrides);
		var protectedAmount = protectionPolicy switch
		{
			CompensationProtectionPolicy.ProtectTakeHome => evaluation.Net,
			CompensationProtectionPolicy.ProtectEmployerCost => evaluation.EmployerCost,
			_ => evaluation.Gross
		};
		var achievedTarget = basis switch
		{
			SalaryInputBasis.TakeHome => evaluation.Net,
			SalaryInputBasis.EmployerCost => evaluation.EmployerCost,
			_ => evaluation.Gross
		};
		var applicationVariance = false;
		if (preserveGross && basis == SalaryInputBasis.EmployerCost && evaluation.StatutoryApplication != null)
		{
			var previous = System.Text.Json.JsonSerializer.Deserialize<SalaryTemplateCalculationDto>(savedRevision!.CalculationSnapshotJson)!;
			applicationVariance = CompensationStatutoryVariance.IsExplained(previous, evaluation.StatutoryApplication,
				CompensationProtectionPolicy.ProtectEmployerCost, evaluation.EmployerCost - input.MonthlyAmount);
			if (applicationVariance) protectedAmount = input.MonthlyAmount;
		}
		return BuildCalculationResponse(
			templateId, versionId, versionNumber, input, effectiveMonth, basis, protectionPolicy, evaluation,
			protectedAmount, achievedTarget, applicationVariance, pfRule, pfEligibility, esiPolicy, esiResolution,
			rules, applicableTaxSlabs, professionalTaxSlabs, cessationMonth);
	}

	private async Task<Dictionary<Guid, SalaryTemplateComponent>> LoadComponentsAsync(IReadOnlyList<SalaryTemplateRule> rules)
	{
		var earningIds = rules.Where(x => x.LineKind == SalaryTemplateLineKind.Earning).Select(x => x.ComponentId).Distinct().ToList();
		var deductionIds = rules.Where(x => x.LineKind == SalaryTemplateLineKind.Deduction).Select(x => x.ComponentId).Distinct().ToList();
		var earnings = earningIds.Count == 0 ? [] : await asyncExecuter.ToListAsync(
			(await earningComponentRepository.GetQueryableAsync()).Where(x => earningIds.Contains(x.Id) && x.IsActive));
		var deductions = deductionIds.Count == 0 ? [] : await asyncExecuter.ToListAsync(
			(await deductionComponentRepository.GetQueryableAsync()).Where(x => deductionIds.Contains(x.Id) && x.IsActive));
		var components = earnings.Select(x => new SalaryTemplateComponent(x.Id, x.Name))
			.Concat(deductions.Select(x => new SalaryTemplateComponent(x.Id, x.Name))).ToDictionary(x => x.Id);
		if (components.Count != earningIds.Count + deductionIds.Count)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateComponentMissing");
		}
		return components;
	}

	private static void MarkCustomizedLines(List<CalculatedSalaryLineDto> lines, IReadOnlyList<SalaryRuleOverrideDto> overrides)
	{
		var ids = overrides.Select(x => x.ComponentId).ToHashSet();
		foreach (var line in lines.Where(x => ids.Contains(x.ComponentId)))
		{
			line.LineSource = "CUSTOMIZED";
		}
	}

	private static SalaryInputBasis ParseSalaryBasis(string value) => value switch
	{
		"GROSS" => SalaryInputBasis.Gross,
		"EMPLOYER_COST" => SalaryInputBasis.EmployerCost,
		_ => throw new BusinessException("HR:Payroll:SalaryTemplateRuleInvalidEnum").WithData("field", "salaryBasis")
	};
	private static CompensationProtectionPolicy ParseProtectionPolicy(string value) => ParseEnum<CompensationProtectionPolicy>(value, nameof(value));
	private static string NormalizeEnum(string? value) => value?.Replace("_", string.Empty).Replace("-", string.Empty) ?? string.Empty;

	private static TEnum ParseEnum<TEnum>(string value, string fieldName) where TEnum : struct, Enum
	{
		if (Enum.TryParse<TEnum>(NormalizeEnum(value), true, out var result))
		{
			return result;
		}
		throw new BusinessException("HR:Payroll:SalaryTemplateRuleInvalidEnum").WithData("field", fieldName);
	}

	private static string ToContractEnum(string value) =>
		string.Concat(value.Select((c, index) => index > 0 && char.IsUpper(c) ? "_" + c : c.ToString())).ToUpperInvariant();

}
