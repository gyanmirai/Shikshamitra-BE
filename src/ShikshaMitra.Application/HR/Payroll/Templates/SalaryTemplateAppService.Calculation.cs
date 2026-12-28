using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Employees;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.Templates;

public partial class SalaryTemplateAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_CompensationRevisions.Manage)]
	public async Task<SalaryTemplateCalculationDto> CalculateAsync(Guid templateVersionId, CalculateSalaryTemplateRequestDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_CompensationRevisions.Manage);
		if (input.EmployeeId.HasValue)
			await employeeAuthorizationService.Value.CheckEmployeeScopedPermissionAsync(input.EmployeeId.Value,
				ShikshaMitraSubmodulePermissions.HR.PayrollManagement_CompensationRevisions.Manage);
		var version = await versionRepository.Value.GetAsync(templateVersionId);
		var template = await templateRepository.Value.GetAsync(version.TemplateId);
		EnsureNotArchived(template);
		if (version.Status != SalaryTemplateStatus.Published)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateVersionNotActive");
		}

		var sourceRules = version.GetRules();
		var rules = ApplyOverrides(sourceRules, input.Overrides);
		return await calculationService.Value.CalculateAsync(rules, input, template.Id, version.Id, version.VersionNumber);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsSalaryTemplates.View)]
	public async Task<SalaryTemplatePreviewDto> PreviewAsync(PreviewSalaryTemplateRequestDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsSalaryTemplates.View);
		ValidatePreviewInput(input);
		if (input.TemplateId.HasValue)
		{
			var template = await templateRepository.Value.GetAsync(input.TemplateId.Value);
			EnsureNotArchived(template);
			var active = FindActive(template, await LoadVersionsAsync(template.Id));
			if (input.ExpectedActiveVersionId != active?.Id || input.ConcurrencyStamp != template.ConcurrencyStamp)
				throw new BusinessException("HR:Payroll:SalaryTemplateSaveConflict");
		}
		else if (input.ExpectedActiveVersionId.HasValue || input.ConcurrencyStamp != null)
			throw new BusinessException("HR:Payroll:SalaryTemplateSaveConflict");
		var result = await CalculatePreviewAsync(input);
		EnsureSampleCanActivate(result);
		return previewProofService.Value.Issue(PreviewBinding(input), result);
	}

	private Task<SalaryTemplateCalculationDto> CalculatePreviewAsync(PreviewSalaryTemplateRequestDto input) =>
		calculationService.Value.CalculateAsync(MapRules(input.Rules), new CalculateSalaryTemplateRequestDto
		{
			StatutoryProfile = input.StatutoryProfile, SalaryBasis = input.SalaryBasis, ProtectionPolicy = input.ProtectionPolicy,
			MonthlyAmount = GrossEarningAllocation.Money(input.MonthlyAmount), EffectiveMonth = input.EffectiveMonth.Date,
			PfApplicable = input.PfApplicable, PfRuleId = input.PfRuleId,
			EsiManagementMode = input.EsiManagementMode, EsiPolicyId = input.EsiPolicyId, EsiExternalReason = input.EsiExternalReason
		}, includeBreakdown: true);

	private static void ValidatePreviewInput(PreviewSalaryTemplateRequestDto input)
	{
		var validation = new PreviewSalaryTemplateRequestDtoValidator().Validate(input);
		if (!validation.IsValid)
			throw new BusinessException("HR:Payroll:SalaryTemplateSampleInvalid")
				.WithData("message", string.Join(" ", validation.Errors.Select(x => x.ErrorMessage)));
	}

	private static PreviewSalaryTemplateRequestDto ToPreview(SaveSalaryTemplateDto input, Guid? templateId = null) => new()
	{
		TemplateId = templateId, ExpectedActiveVersionId = input.ExpectedActiveVersionId, ConcurrencyStamp = input.ConcurrencyStamp,
		StatutoryProfile = input.StatutoryProfile, Rules = input.Rules, SalaryBasis = input.DefaultSalaryBasis, ProtectionPolicy = input.DefaultProtectionPolicy,
		MonthlyAmount = input.SampleMonthlyAmount, EffectiveMonth = input.SampleEffectiveMonth,
		PfApplicable = input.DefaultPfApplicable, PfRuleId = input.DefaultPfRuleId,
		EsiManagementMode = input.DefaultEsiManagementMode, EsiPolicyId = input.DefaultEsiPolicyId, EsiExternalReason = input.DefaultEsiExternalReason
	};

	private static object PreviewBinding(PreviewSalaryTemplateRequestDto input) => new
	{
		input.TemplateId, input.ExpectedActiveVersionId, input.ConcurrencyStamp, input.StatutoryProfile,
		Rules = MapRules(input.Rules).OrderBy(x => x.DisplayOrder).Select(x => x with
		{
			Value = x.FormulaType == SalaryTemplateFormulaType.FixedAmount && x.Value.HasValue
				? GrossEarningAllocation.Money(x.Value.Value) : x.Value
		}).ToArray(),
		SalaryBasis = ParseSalaryBasis(input.SalaryBasis), ProtectionPolicy = ParseProtectionPolicy(input.ProtectionPolicy),
		MonthlyAmount = GrossEarningAllocation.Money(input.MonthlyAmount), EffectiveMonth = input.EffectiveMonth.ToString("yyyy-MM"),
		input.PfApplicable, input.PfRuleId, input.EsiManagementMode, input.EsiPolicyId, input.EsiExternalReason
	};

	internal static List<SalaryTemplateRule> ApplyOverrides(
		IReadOnlyList<SalaryTemplateRule> source,
		IReadOnlyList<SalaryRuleOverrideDto> overrides)
	{
		if (overrides.Count == 0)
		{
			return source.ToList();
		}
		if (overrides.Select(x => x.ComponentId).Distinct().Count() != overrides.Count)
		{
			throw new BusinessException("HR:Payroll:CompensationOverrideDuplicate");
		}
		var overrideByComponent = overrides.ToDictionary(x => x.ComponentId);
		foreach (var componentId in overrideByComponent.Keys)
		{
			var original = source.SingleOrDefault(x => x.ComponentId == componentId)
				?? throw new BusinessException("HR:Payroll:CompensationOverrideComponentInvalid").WithData("componentId", componentId);
			if (original.SemanticType is not (PayrollComponentSemanticType.Basic or PayrollComponentSemanticType.DearnessAllowance or PayrollComponentSemanticType.Ordinary))
			{
				throw new BusinessException("HR:Payroll:CompensationOverrideLocked").WithData("componentId", componentId);
			}
		}
		var codesByComponent = source.ToDictionary(x => x.ComponentId, x => x.Code);
		return source.Select(rule =>
		{
			if (!overrideByComponent.TryGetValue(rule.ComponentId, out var value))
			{
				return rule;
			}
			var formula = ParseEnum<SalaryTemplateFormulaType>(value.FormulaType, nameof(value.FormulaType));
			if (formula is SalaryTemplateFormulaType.RemainderOfGross or SalaryTemplateFormulaType.EmployeeProvidentFund or SalaryTemplateFormulaType.ProfessionalTax)
			{
				throw new BusinessException("HR:Payroll:CompensationOverrideFormulaLocked").WithData("componentId", rule.ComponentId);
			}
			return rule with
			{
				FormulaType = formula,
				Value = value.Value,
				BasisCode = value.BasisComponentId.HasValue
					? codesByComponent.GetValueOrDefault(value.BasisComponentId.Value)
					: null
			};
		}).ToList();
	}
}
