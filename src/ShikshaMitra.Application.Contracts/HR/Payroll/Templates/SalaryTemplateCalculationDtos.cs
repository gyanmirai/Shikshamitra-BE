using System;
using ShikshaMitra.HR.Payroll.Statutory;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.Templates;

public class SalaryRuleOverrideDto
{
	public Guid ComponentId { get; set; }
	public string FormulaType { get; set; } = "FIXED_AMOUNT";
	public decimal? Value { get; set; }
	public Guid? BasisComponentId { get; set; }
}

public class CalculateSalaryTemplateRequestDto
{
	[Volo.Abp.Auditing.DisableAuditing]
	public PayrollStatutoryProfile? StatutoryProfileOverride { get; set; }
	public string? StatutoryProfileConcurrencyStamp { get; set; }
	public bool StatutoryProfileUpdatePf { get; set; } = true;
	public bool StatutoryProfileUpdateEsic { get; set; } = true;
	public PfEnrollmentDeclaration PfEnrollment { get; set; } = new();
	public string SalaryBasis { get; set; } = "EMPLOYER_COST";
	[System.Text.Json.Serialization.JsonIgnore]
	public string ProtectionPolicy { get => SalaryBasis == "EMPLOYER_COST" ? "PROTECT_EMPLOYER_COST" : "PROTECT_GROSS"; set { } }
	public decimal MonthlyAmount { get; set; }
	public DateTime EffectiveMonth { get; set; } = CurrentUtcMonth();
	public Guid? EmployeeId { get; set; }
	[System.Text.Json.Serialization.JsonRequired]
	public bool PfApplicable { get; set; }
	public Guid? PfRuleId { get; set; }
	public string EsiManagementMode { get; set; } = EsiManagement.InPlatform;
	public Guid? EsiPolicyId { get; set; }
	public string? EsiExternalReason { get; set; }
	public string StatutoryProfile { get; set; } = string.Empty;
	public List<SalaryRuleOverrideDto> Overrides { get; set; } = [];
	public string? CustomizationReason { get; set; }

	private static DateTime CurrentUtcMonth()
	{
		var now = TimeProvider.System.GetUtcNow();
		return new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
	}
}

public class PreviewSalaryTemplateRequestDto
{
	public string StatutoryProfile { get; set; } = string.Empty;
	public Guid? TemplateId { get; set; }
	public Guid? ExpectedActiveVersionId { get; set; }
	public string? ConcurrencyStamp { get; set; }
	public List<SalaryTemplateRuleDto> Rules { get; set; } = [];
	public string SalaryBasis { get; set; } = "EMPLOYER_COST";
	[System.Text.Json.Serialization.JsonIgnore]
	public string ProtectionPolicy { get => SalaryBasis == "EMPLOYER_COST" ? "PROTECT_EMPLOYER_COST" : "PROTECT_GROSS"; set { } }
	public decimal MonthlyAmount { get; set; }
	public DateTime EffectiveMonth { get; set; }
	public bool PfApplicable { get; set; }
	public Guid? PfRuleId { get; set; }
	public string EsiManagementMode { get; set; } = EsiManagement.InPlatform;
	public Guid? EsiPolicyId { get; set; }
	public string? EsiExternalReason { get; set; }
}

public class SalaryTemplatePreviewDto
{
	public bool IsSample { get; set; } = true;
	public string PreviewToken { get; set; } = string.Empty;
	public DateTime ExpiresAt { get; set; }
	public SalaryTemplateCalculationDto Calculation { get; set; } = new();
}

public class CalculatedSalaryLineDto
{
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public SalaryLineCalculationDetailDto? CalculationDetail { get; set; }
	public decimal? FormulaValue { get; set; }
	public Guid? BasisComponentId { get; set; }
	public Guid ComponentId { get; set; }
	public string Code { get; set; } = string.Empty;
	public string Name { get; set; } = string.Empty;
	public decimal Amount { get; set; }
	public string SemanticType { get; set; } = "ORDINARY";
	public string FormulaType { get; set; } = "FIXED_AMOUNT";
	public bool IsStatutory { get; set; }
	public string LineSource { get; set; } = "TEMPLATE";
	public bool Persistable { get; set; } = true;
}

public sealed record SalaryLineCalculationDetailDto(
	decimal? BasisAmount = null,
	string? BasisName = null,
	decimal? RatePercent = null,
	decimal? WageCeilingApplied = null,
	decimal? SlabFrom = null,
	decimal? SlabTo = null,
	string? Treatment = null);

public class SalaryTemplateTargetResultDto
{
	public decimal Requested { get; set; }
	public decimal Achieved { get; set; }
	public decimal Difference { get; set; }
	public bool IsExplainedByEnrollment { get; set; }
	public bool IsExact { get; set; }
}

public class SalaryTemplateUnclassifiedEarningDto
{
	public Guid ComponentId { get; set; }
	public string Name { get; set; } = string.Empty;
}

public class SalaryTemplateEsiPreviewDto
{
	public Guid? PolicyId { get; set; }
	public string? PolicyName { get; set; }
	public string ManagementMode { get; set; } = EsiManagement.InPlatform;
	public decimal EligibilityWages { get; set; }
	public decimal EmployeePercentage { get; set; }
	public decimal EmployerPercentage { get; set; }
	public EsiCalculationSettings CalculationSettings { get; set; } = new();
	public Guid? ConfigurationId { get; set; }
	public bool IsConfigured { get; set; }
	public bool IsCovered { get; set; }
	public bool CanCalculate { get; set; }
	public bool RegistrationPending { get; set; }
	public string? CoverageDecision { get; set; }
	public decimal StatutoryWages { get; set; }
	public decimal WageCeiling { get; set; }
	public decimal EmployeeContribution { get; set; }
	public decimal EmployerContribution { get; set; }
	public decimal GovernmentContribution { get; set; }
	public Guid? RuleId { get; set; }
	public int? RuleVersion { get; set; }
	public List<string> IssueCodes { get; set; } = [];
	public List<SalaryTemplateUnclassifiedEarningDto> UnclassifiedEarnings { get; set; } = [];
}

public class SalaryTemplateCalculationDto
{
	public List<ShikshaMitra.HR.Payroll.Compensation.SalaryStatutorySummaryDto> StatutorySummary { get; set; } = [];
	public PayrollStatutoryApplication? StatutoryApplication { get; set; }
	public PfEnrollmentDeclaration PfEnrollment { get; set; } = new();
	public PfEligibilityDecision? PfEligibility { get; set; }
	public Guid TemplateId { get; set; }
	public Guid TemplateVersionId { get; set; }
	public int TemplateVersion { get; set; }
	public string SalaryBasis { get; set; } = "GROSS";
	public string ProtectionPolicy { get; set; } = "PROTECT_GROSS";
	public decimal QuotedMonthlyAmount { get; set; }
	public DateTime EffectiveMonth { get; set; }
	public decimal GrossSalary { get; set; }
	public decimal BasicSalary { get; set; }
	public decimal TotalDeductions { get; set; }
	public decimal NetSalary { get; set; }
	public decimal EmployerContributionTotal { get; set; }
	public decimal EmployerCost { get; set; }
	public decimal ProtectedMonthlyAmount { get; set; }
	public SalaryTemplateTargetResultDto TargetResult { get; set; } = new();
	public SalaryTemplateEsiPreviewDto EmployeeStateInsurance { get; set; } = new();
	public List<CalculatedSalaryLineDto> Earnings { get; set; } = [];
	public List<CalculatedSalaryLineDto> Deductions { get; set; } = [];
	public List<CalculatedSalaryLineDto> EmployerContributions { get; set; } = [];
	public List<string> FormulaTrace { get; set; } = [];
	public List<string> Warnings { get; set; } = [];
	public Guid? PfRuleId { get; set; }
	public string EsiManagementMode { get; set; } = EsiManagement.InPlatform;
	public Guid? EsiPolicyId { get; set; }
	public string? EsiExternalReason { get; set; }
	public int? PfRuleVersion { get; set; }
	public string ProfessionalTaxProfile { get; set; } = string.Empty;
	public DateTime GeneratedAt { get; set; }
}
