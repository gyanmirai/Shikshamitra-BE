using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.Statutory;

public class StatutoryRuleVersionDto
{
	public Guid Id { get; set; }
	public string SchemeCode { get; set; } = StatutorySchemeCodes.EmployeeStateInsurance;
	public string JurisdictionCode { get; set; } = "IN";
	public int Version { get; set; }
	public DateTime EffectiveFrom { get; set; }
	public DateTime? EffectiveTo { get; set; }
	public int EstablishmentThreshold { get; set; }
	public decimal StandardWageCeiling { get; set; }
	public decimal DisabilityWageCeiling { get; set; }
	public decimal EmployeePercentage { get; set; }
	public decimal EmployeeShareDailyWageExemption { get; set; }
	public decimal EmployerPercentage { get; set; }
	public decimal ExclusionCapPercentage { get; set; }
	public decimal InKindCapPercentage { get; set; }
	public string RoundingPolicy { get; set; } = nameof(StatutoryRoundingPolicy.NextHigherRupee);
	public string SourceUrl { get; set; } = string.Empty;
	public DateTime SourceVerifiedOn { get; set; }
}

public class StatutoryEstablishmentDto
{
	public Guid? Id { get; set; }
	public string SchemeCode { get; set; } = StatutorySchemeCodes.EmployeeStateInsurance;
	public string JurisdictionCode { get; set; } = string.Empty;
	public string? RegistrationNumber { get; set; }
	public int EmployeeCount { get; set; }
	public DateTime? CoveredSince { get; set; }
	public DateTime? BenefitsActiveFrom { get; set; }
	public string Status { get; set; } = nameof(StatutoryEstablishmentStatus.Draft);
	public string? EvidenceReference { get; set; }
	public Guid? ConfirmedByUserId { get; set; }
	public DateTime? ConfirmedAt { get; set; }
	public bool CanActivate { get; set; }
}

public class ConfigureStatutoryEstablishmentDto
{
	public string JurisdictionCode { get; set; } = string.Empty;
	public string? RegistrationNumber { get; set; }
	public int EmployeeCount { get; set; }
	public DateTime? CoveredSince { get; set; }
	public DateTime? BenefitsActiveFrom { get; set; }
	public string? EvidenceReference { get; set; }
}

public class PayrollComponentStatutoryTreatmentDto
{
	public Guid ComponentId { get; set; }
	public string ComponentName { get; set; } = string.Empty;
	public string Treatment { get; set; } = nameof(StatutoryWageTreatment.Unclassified);
	public DateTime EffectiveFrom { get; set; }
	public DateTime? EffectiveTo { get; set; }
}

public class UpdatePayrollComponentStatutoryTreatmentsDto
{
	public List<PayrollComponentStatutoryTreatmentDto> Items { get; set; } = [];
}

public class EmployeeStatutoryEnrollmentDto
{
	public Guid? Id { get; set; }
	public Guid EmployeeId { get; set; }
	public string SchemeCode { get; set; } = StatutorySchemeCodes.EmployeeStateInsurance;
	public string Status { get; set; } = nameof(EmployeeStatutoryEnrollmentStatus.PendingReview);
	public string WageCeilingCategory { get; set; } = nameof(StatutoryWageCeilingCategory.Standard);
	public string? InsuranceNumber { get; set; }
	public DateTime? CoveredFrom { get; set; }
	public DateTime? CoveredTo { get; set; }
	public DateTime? ContributionPeriodEnd { get; set; }
	public string? StatusReason { get; set; }
	public bool EmployerShareReliefEligible { get; set; }
	public DateTime? EmployerShareReliefFrom { get; set; }
	public DateTime? EmployerShareReliefTo { get; set; }
	public string? DisabilityEvidenceReference { get; set; }
}

public class UpdateEmployeeStatutoryEnrollmentDto
{
	public string Status { get; set; } = nameof(EmployeeStatutoryEnrollmentStatus.PendingReview);
	public string WageCeilingCategory { get; set; } = nameof(StatutoryWageCeilingCategory.Standard);
	public DateTime? CoveredFrom { get; set; }
	public DateTime? CoveredTo { get; set; }
	public DateTime? ContributionPeriodEnd { get; set; }
	public string? StatusReason { get; set; }
	public bool EmployerShareReliefEligible { get; set; }
	public DateTime? EmployerShareReliefFrom { get; set; }
	public DateTime? EmployerShareReliefTo { get; set; }
	public string? DisabilityEvidenceReference { get; set; }
}

public class CreateStatutoryOverrideDto
{
	public string OverrideType { get; set; } = nameof(StatutoryOverrideType.ForceCovered);
	public decimal? Amount { get; set; }
	public string Reason { get; set; } = string.Empty;
	public string? EvidenceReference { get; set; }
	public DateTime EffectiveFrom { get; set; }
	public DateTime EffectiveTo { get; set; }
}

public class StatutoryOverrideDto
{
	public Guid Id { get; set; }
	public Guid EmployeeId { get; set; }
	public string SchemeCode { get; set; } = StatutorySchemeCodes.EmployeeStateInsurance;
	public string OverrideType { get; set; } = string.Empty;
	public decimal? Amount { get; set; }
	public string Reason { get; set; } = string.Empty;
	public string? EvidenceReference { get; set; }
	public DateTime EffectiveFrom { get; set; }
	public DateTime EffectiveTo { get; set; }
	public Guid? ApprovedByUserId { get; set; }
	public DateTime ApprovedAt { get; set; }
}
