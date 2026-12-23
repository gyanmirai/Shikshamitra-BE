using System;
using ShikshaMitra.HR.Payroll.Statutory;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.Templates;

public class SalaryTemplateRuleDto
{
	public string Code { get; set; } = string.Empty;
	public Guid ComponentId { get; set; }
	public string LineKind { get; set; } = "EARNING";
	public string FormulaType { get; set; } = "FIXED_AMOUNT";
	public string SemanticType { get; set; } = "ORDINARY";
	public decimal? Value { get; set; }
	public string? BasisCode { get; set; }
	public Guid? BasisComponentId { get; set; }
	public int DisplayOrder { get; set; }
}

public class SalaryTemplateComponentCatalogItemDto
{
	public string CalculationType { get; set; } = "AMOUNT";
	public string? CalculationBase { get; set; }
	public decimal? DefaultValue { get; set; }
	public Guid? BasisComponentId { get; set; }
	public Guid ComponentId { get; set; }
	public string Name { get; set; } = string.Empty;
	public string? Description { get; set; }
	public string LineKind { get; set; } = "EARNING";
}

public class SalaryTemplateComponentCatalogDto
{
	public List<SalaryTemplateComponentCatalogItemDto> Items { get; set; } = [];
}

public class SaveSalaryTemplateDto
{
	public string StatutoryProfile { get; set; } = string.Empty;
	public string PreviewToken { get; set; } = string.Empty;
	public decimal SampleMonthlyAmount { get; set; }
	public DateTime SampleEffectiveMonth { get; set; }

	public string Name { get; set; } = string.Empty;
	public string? Description { get; set; }
	public string DefaultSalaryBasis { get; set; } = "EMPLOYER_COST";
	[System.Text.Json.Serialization.JsonIgnore]
	public string DefaultProtectionPolicy { get => DefaultSalaryBasis == "EMPLOYER_COST" ? "PROTECT_EMPLOYER_COST" : "PROTECT_GROSS"; set { } }
	public bool DefaultPfApplicable { get; set; }
	public Guid? DefaultPfRuleId { get; set; }
	public string DefaultEsiManagementMode { get; set; } = EsiManagement.InPlatform;
	public Guid? DefaultEsiPolicyId { get; set; }
	public string? DefaultEsiExternalReason { get; set; }
	public List<SalaryTemplateRuleDto> Rules { get; set; } = [];
	public string IdempotencyKey { get; set; } = string.Empty;
	public Guid? ExpectedActiveVersionId { get; set; }
	public string? ConcurrencyStamp { get; set; }
}

public class ArchiveSalaryTemplateDto
{
	public Guid? ReplacementDefaultTemplateId { get; set; }
}

public class SalaryTemplateVersionDto : EntityDto<Guid>
{
	public int VersionNumber { get; set; }
	public string Status { get; set; } = "ACTIVE";
	public DateTime? ActivatedAt { get; set; }
	public string DefaultSalaryBasis { get; set; } = "GROSS";
	public string DefaultProtectionPolicy { get; set; } = "PROTECT_GROSS";
	public bool DefaultPfApplicable { get; set; }
	public Guid? DefaultPfRuleId { get; set; }
	public string DefaultEsiManagementMode { get; set; } = EsiManagement.InPlatform;
	public Guid? DefaultEsiPolicyId { get; set; }
	public string? DefaultEsiExternalReason { get; set; }
	public List<SalaryTemplateRuleDto> Rules { get; set; } = [];
}

public class SalaryTemplateDto : EntityDto<Guid>
{
	public string Name { get; set; } = string.Empty;
	public string? Description { get; set; }
	public string Status { get; set; } = "NEEDS_SETUP";
	public bool IsDefault { get; set; }
	public int? ActiveVersion { get; set; }
	public int VersionCount { get; set; }
	public DateTime UpdatedAt { get; set; }
	public string ConcurrencyStamp { get; set; } = string.Empty;
	public SalaryTemplateVersionDto EditableVersion { get; set; } = new();
}

public class SalaryTemplateListDto
{
	public List<SalaryTemplateDto> Items { get; set; } = [];
}

public class SalaryTemplateVersionListDto
{
	public List<SalaryTemplateVersionDto> Items { get; set; } = [];
}
