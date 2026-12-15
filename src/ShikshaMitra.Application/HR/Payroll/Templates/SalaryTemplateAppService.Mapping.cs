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
	private static SalaryTemplateDto Map(
		SalaryStructureTemplate template,
		IReadOnlyList<SalaryStructureTemplateVersion> versions)
	{
		var active = FindActive(template, versions);
		var editable = active ?? versions.Single(x => x.VersionNumber == template.LatestVersion);
		return Map(template, active, editable, versions.Count);
	}

	private static SalaryTemplateDto Map(
		SalaryStructureTemplate template,
		SalaryStructureTemplateVersion? active,
		SalaryStructureTemplateVersion editable,
		int versionCount)
	{
		var requiresSetup = active == null || RequiresSetup(active);
		return new SalaryTemplateDto
		{
			Id = template.Id,
			Name = template.Name,
			Description = template.Description,
			Status = template.Status == SalaryTemplateStatus.Archived ? "ARCHIVED" : requiresSetup ? "NEEDS_SETUP" : "ACTIVE",
			IsDefault = template.IsDefault,
			ActiveVersion = active?.VersionNumber,
			VersionCount = versionCount,
			UpdatedAt = template.LastModificationTime ?? template.CreationTime,
			ConcurrencyStamp = template.ConcurrencyStamp,
			EditableVersion = MapVersion(editable, template.PublishedVersion)
		};
	}

	private static SalaryTemplateVersionDto MapVersion(SalaryStructureTemplateVersion version, int? activeVersion) => new()
	{
		Id = version.Id,
		VersionNumber = version.VersionNumber,
		Status = version.Status == SalaryTemplateStatus.Draft ? "RECOVERED" : version.VersionNumber == activeVersion ? "ACTIVE" : "REPLACED",
		ActivatedAt = version.PublishedAt,
		DefaultSalaryBasis = ToContractEnum(version.DefaultSalaryBasis.ToString()),
		DefaultProtectionPolicy = ToContractEnum(version.DefaultProtectionPolicy.ToString()),
		DefaultPfApplicable = version.DefaultPfApplicable,
		DefaultPfRuleId = version.DefaultPfRuleId,
		DefaultEsiManagementMode = version.DefaultEsiManagementMode, DefaultEsiPolicyId = version.DefaultEsiPolicyId, DefaultEsiExternalReason = version.DefaultEsiExternalReason,
		Rules = MapRulesForContract(version.GetRules())
	};

	internal static bool RequiresSetup(SalaryStructureTemplateVersion? version) =>
		version != null && (
			version.DefaultEsiManagementMode == EsiManagement.InPlatform && !version.DefaultEsiPolicyId.HasValue ||
			version.GetRules().Any(x => x.FormulaType == SalaryTemplateFormulaType.EmployeeProvidentFund) && !version.DefaultPfRuleId.HasValue);

	private static List<SalaryTemplateRule> MapRules(IEnumerable<SalaryTemplateRuleDto> rules)
	{
		var inputs = rules.ToList();
		var codesByComponentId = inputs.Where(x => x.ComponentId != Guid.Empty).GroupBy(x => x.ComponentId)
			.ToDictionary(x => x.Key, x => BuildRuleCode(x.Key));
		return inputs.Select(x => new SalaryTemplateRule(
			codesByComponentId.GetValueOrDefault(x.ComponentId, BuildRuleCode(x.ComponentId)),
			x.ComponentId,
			ParseEnum<SalaryTemplateLineKind>(x.LineKind, nameof(x.LineKind)),
			ParseEnum<SalaryTemplateFormulaType>(x.FormulaType, nameof(x.FormulaType)),
			ParseEnum<PayrollComponentSemanticType>(x.SemanticType, nameof(x.SemanticType)),
			x.Value,
			x.BasisComponentId.HasValue ? codesByComponentId.GetValueOrDefault(x.BasisComponentId.Value) : null,
			x.DisplayOrder)).Select(rule => rule.FormulaType == SalaryTemplateFormulaType.FixedAmount && rule.Value.HasValue
			? rule with { Value = GrossEarningAllocation.Money(rule.Value.Value) } : rule).ToList();
	}

	private static List<SalaryTemplateRuleDto> MapRulesForContract(IReadOnlyList<SalaryTemplateRule> rules)
	{
		var componentIdsByCode = rules.ToDictionary(x => x.Code, x => x.ComponentId, StringComparer.OrdinalIgnoreCase);
		return rules.OrderBy(x => x.DisplayOrder).Select(rule => new SalaryTemplateRuleDto
		{
			Code = rule.Code,
			ComponentId = rule.ComponentId,
			LineKind = ToContractEnum(rule.LineKind.ToString()),
			FormulaType = ToContractEnum(rule.FormulaType.ToString()),
			SemanticType = ToContractEnum(rule.SemanticType.ToString()),
			Value = rule.Value,
			BasisCode = rule.BasisCode,
			BasisComponentId = string.IsNullOrWhiteSpace(rule.BasisCode) ? null : componentIdsByCode.GetValueOrDefault(rule.BasisCode),
			DisplayOrder = rule.DisplayOrder
		}).ToList();
	}

	private static string BuildRuleCode(Guid componentId) => $"COMPONENT_{componentId:N}".ToUpperInvariant();
	private static SalaryInputBasis ParseSalaryBasis(string value) => ParseEnum<SalaryInputBasis>(value, nameof(value));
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
