using System;
using ShikshaMitra.HR.Payroll.Statutory;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentValidation;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Templates;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.Compensation;

public class SaveEmployeeCompensationDto
{
	[Volo.Abp.Auditing.DisableAuditing]
	public PayrollStatutoryProfile? StatutoryProfileOverride { get; set; }
	public string? StatutoryProfileConcurrencyStamp { get; set; }
	public bool StatutoryProfileUpdatePf { get; set; } = true;
	public bool StatutoryProfileUpdateEsic { get; set; } = true;
	public PfEnrollmentDeclaration PfEnrollment { get; set; } = new();
	public Guid TemplateVersionId { get; set; }
	public string SalaryBasis { get; set; } = "EMPLOYER_COST";
	[System.Text.Json.Serialization.JsonIgnore]
	public string ProtectionPolicy { get => SalaryBasis == "EMPLOYER_COST" ? "PROTECT_EMPLOYER_COST" : "PROTECT_GROSS"; set { } }
	public decimal MonthlyAmount { get; set; }
	public DateTime EffectiveMonth { get; set; }
	[System.Text.Json.Serialization.JsonRequired]
	public bool PfApplicable { get; set; }
	public Guid? PfRuleId { get; set; }
	public bool? ExpectedPfHandledExternally { get; set; }
	public string EsiManagementMode { get; set; } = EsiManagement.InPlatform;
	public Guid? EsiPolicyId { get; set; }
	public Guid? ExpectedEsiPolicyVersionId { get; set; }
	public string? EsiExternalReason { get; set; }
	public string StatutoryProfile { get; set; } = string.Empty;
	public List<SalaryRuleOverrideDto> Overrides { get; set; } = [];
	public string? CustomizationReason { get; set; }
	public string IdempotencyKey { get; set; } = string.Empty;
	public int? ExpectedRevision { get; set; }
}

public class CompensationRevisionLineDto : EntityDto<Guid>
{
	public Guid? ComponentId { get; set; }
	public string Name { get; set; } = string.Empty;
	public string? Description { get; set; }
	public decimal Amount { get; set; }
	public bool IsEarning { get; set; }
	public string SemanticType { get; set; } = "ORDINARY";
	public string Source { get; set; } = "TEMPLATE";
	public int DisplayOrder { get; set; }
}

public class CompensationRevisionDto : EntityDto<Guid>
{
	public EmployeeStatutoryProfileDto? SavedStatutoryProfile { get; set; }
	public PfEnrollmentDeclaration PfEnrollment { get; set; } = new();
	public PfEligibilityDecision? PfEligibility { get; set; }
	public Guid EmployeeId { get; set; }
	public int RevisionNumber { get; set; }
	public DateTime EffectiveMonth { get; set; }
	public string Status { get; set; } = "EFFECTIVE";
	public bool IsCurrent { get; set; }
	public bool IsScheduled { get; set; }
	public string SalaryBasis { get; set; } = "EMPLOYER_COST";
	public string ProtectionPolicy { get; set; } = "PROTECT_EMPLOYER_COST";
	public decimal QuotedMonthlyAmount { get; set; }
	public decimal ProtectedMonthlyAmount { get; set; }
	public decimal GrossSalary { get; set; }
	public decimal NetSalary { get; set; }
	public decimal EmployerCost { get; set; }
	public Guid? SourceSalaryTemplateId { get; set; }
	public Guid? SourceSalaryTemplateVersionId { get; set; }
	public int? SourceSalaryTemplateVersion { get; set; }
	public Guid? PfRuleId { get; set; }
	public string EsiManagementMode { get; set; } = EsiManagement.InPlatform;
	public Guid? EsiPolicyId { get; set; }
	public string? EsiExternalReason { get; set; }
	public string StatutoryProfile { get; set; } = string.Empty;
	public bool IsCustomized { get; set; }
	public List<SalaryRuleOverrideDto> Overrides { get; set; } = [];
	public string? CustomizationReason { get; set; }
	public List<string> Warnings { get; set; } = [];
	public EmployeeActivationReadinessDto ActivationReadiness { get; set; } = new();
	public string? CalculationSnapshotJson { get; set; }
	public Guid? CreatorId { get; set; }
	public Guid? SavedByUserId { get; set; }
	public DateTime? SavedAt { get; set; }
	public List<CompensationRevisionLineDto> Lines { get; set; } = [];
	// Saved calculation amounts for display only; never persisted as manual salary components.
	public List<CalculatedSalaryLineDto> EstimatedStatutoryDeductions { get; set; } = [];
}

public class CompensationRevisionListDto
{
	public List<CompensationRevisionDto> Items { get; set; } = [];
}

public interface ICompensationRevisionAppService : IApplicationService
{
	Task<CompensationRevisionListDto> GetListAsync(Guid employeeId);
	Task<CompensationRevisionDto?> GetEffectiveAsync(Guid employeeId, DateTime month);
	Task<CompensationRevisionDto> SaveAsync(Guid employeeId, SaveEmployeeCompensationDto input);
	Task<ProtectionMigrationPreviewDto> PreviewProtectionMigrationAsync(Guid employeeId, PreviewProtectionMigrationDto input);
	Task<CompensationRevisionDto> ApplyProtectionMigrationAsync(Guid employeeId, ApplyProtectionMigrationDto input);
}

public class SaveEmployeeCompensationDtoValidator : AbstractValidator<SaveEmployeeCompensationDto>
{
	public SaveEmployeeCompensationDtoValidator()
	{
		RuleFor(x => x.TemplateVersionId).NotEmpty();
		RuleFor(x => x.SalaryBasis).Must(x => x is "GROSS" or "EMPLOYER_COST");
		RuleFor(x => x.MonthlyAmount).GreaterThan(0m).LessThanOrEqualTo(100_000_000m)
			.PrecisionScale(18, 2, true).WithMessage("Use up to two decimal places for the monthly amount.");
		RuleFor(x => x.EffectiveMonth).Must(x => x.Day == 1);
		RuleFor(x => x.ExpectedEsiPolicyVersionId).NotEmpty().When(x => x.EsiManagementMode == EsiManagement.InPlatform)
			.WithMessage("Preview salary before saving to confirm the effective ESIC policy version.");
		RuleFor(x => x.StatutoryProfile).Must(PayrollJurisdiction.IsSupported).WithMessage("Choose an Indian state or union territory.");
		RuleFor(x => x.IdempotencyKey).NotEmpty().MaximumLength(100);
		RuleFor(x => x.CustomizationReason).NotEmpty().MaximumLength(500).When(x => x.Overrides.Count > 0);
		RuleForEach(x => x.Overrides).SetValidator(new SalaryRuleOverrideDtoValidator());
	}
}
