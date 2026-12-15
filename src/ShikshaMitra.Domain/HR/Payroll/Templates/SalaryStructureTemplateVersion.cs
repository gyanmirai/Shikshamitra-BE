using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.Templates;

public class SalaryStructureTemplateVersion : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid TemplateId { get; private set; }
	public int VersionNumber { get; private set; }
	public SalaryTemplateStatus Status { get; private set; }
	public string RulesJson { get; private set; } = "[]";
	public SalaryInputBasis DefaultSalaryBasis { get; private set; }
	public CompensationProtectionPolicy DefaultProtectionPolicy { get; private set; }
	public bool DefaultPfApplicable { get; private set; }
	public Guid? DefaultPfRuleId { get; private set; }
	public string DefaultEsiManagementMode { get; private set; } = ShikshaMitra.HR.Payroll.Statutory.EsiManagement.InPlatform;
	public Guid? DefaultEsiPolicyId { get; private set; }
	public string? DefaultEsiExternalReason { get; private set; }
	public string SaveOperationKey { get; private set; } = string.Empty;
	public DateTime? PublishedAt { get; private set; }


	public void SetEsiAssignment(string mode, Guid? policyId, string? reason)
	{
		if (Status != SalaryTemplateStatus.Draft) throw new BusinessException("HR:Payroll:SalaryTemplateVersionImmutable");
		ShikshaMitra.HR.Payroll.Statutory.EsiManagement.Validate(mode, policyId, reason);
		DefaultEsiManagementMode = mode; DefaultEsiPolicyId = policyId; DefaultEsiExternalReason = mode == "EXTERNAL" ? reason?.Trim() : null;
	}

	protected SalaryStructureTemplateVersion()
	{
	}

	public SalaryStructureTemplateVersion(
		Guid id,
		Guid? tenantId,
		Guid templateId,
		int versionNumber,
		IReadOnlyList<SalaryTemplateRule> rules,
		SalaryInputBasis defaultSalaryBasis = SalaryInputBasis.EmployerCost,
		CompensationProtectionPolicy defaultProtectionPolicy = CompensationProtectionPolicy.ProtectEmployerCost,
		bool defaultPfApplicable = false,
		Guid? defaultPfRuleId = null,
		string? saveOperationKey = null) : base(id)
	{
		TenantId = tenantId;
		TemplateId = templateId;
		VersionNumber = versionNumber;
		Status = SalaryTemplateStatus.Draft;
		DefaultSalaryBasis = defaultSalaryBasis;
		DefaultProtectionPolicy = defaultProtectionPolicy;
		SetPfDefaults(defaultPfApplicable, defaultPfRuleId);
		SaveOperationKey = string.IsNullOrWhiteSpace(saveOperationKey) ? Guid.NewGuid().ToString("N") : saveOperationKey.Trim();
		SetRules(rules);
	}

	public IReadOnlyList<SalaryTemplateRule> GetRules() =>
		JsonSerializer.Deserialize<List<SalaryTemplateRule>>(RulesJson) ?? [];

	public void SetRules(IReadOnlyList<SalaryTemplateRule> rules)
	{
		if (Status != SalaryTemplateStatus.Draft)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateVersionImmutable");
		}

		RulesJson = JsonSerializer.Serialize(rules ?? []);
	}

	public void SetQuoteDefaults(
		SalaryInputBasis defaultSalaryBasis,
		CompensationProtectionPolicy defaultProtectionPolicy)
	{
		if (Status != SalaryTemplateStatus.Draft)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateVersionImmutable");
		}

		DefaultSalaryBasis = defaultSalaryBasis;
		DefaultProtectionPolicy = defaultProtectionPolicy;
	}

	public void SetPfDefaults(bool defaultPfApplicable, Guid? defaultPfRuleId)
	{
		if (Status != SalaryTemplateStatus.Draft)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateVersionImmutable");
		}

		if (defaultPfApplicable && !defaultPfRuleId.HasValue)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplatePfRuleRequired");
		}

		DefaultPfApplicable = defaultPfApplicable;
		DefaultPfRuleId = defaultPfRuleId;
	}

	public void MigratePfDefaults(Guid defaultPfRuleId)
	{
		if (defaultPfRuleId == Guid.Empty || DefaultPfRuleId.HasValue ||
			!GetRules().Any(x => x.FormulaType == SalaryTemplateFormulaType.EmployeeProvidentFund))
		{
			throw new BusinessException("HR:Payroll:SalaryTemplatePfMigrationInvalid");
		}

		DefaultPfApplicable = true;
		DefaultPfRuleId = defaultPfRuleId;
	}

	public void SetSaveOperationKey(string saveOperationKey)
	{
		if (Status != SalaryTemplateStatus.Draft)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateVersionImmutable");
		}

		SaveOperationKey = Check.NotNullOrWhiteSpace(saveOperationKey, nameof(saveOperationKey), 100).Trim();
	}

	public void Publish(DateTime publishedAt)
	{
		if (Status != SalaryTemplateStatus.Draft)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateVersionImmutable");
		}

		Status = SalaryTemplateStatus.Published;
		PublishedAt = publishedAt;
	}
}

public sealed record SalaryTemplateRule(
	string Code,
	Guid ComponentId,
	SalaryTemplateLineKind LineKind,
	SalaryTemplateFormulaType FormulaType,
	PayrollComponentSemanticType SemanticType,
	decimal? Value,
	string? BasisCode,
	int DisplayOrder);
