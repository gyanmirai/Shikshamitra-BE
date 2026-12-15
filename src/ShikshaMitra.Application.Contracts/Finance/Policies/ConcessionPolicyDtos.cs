using System;
using System.Collections.Generic;
using System.Linq;
using FluentValidation;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Domain.Finance.Policies;

public class ConcessionPolicyDto : EntityDto<Guid>, ICurrentPolicyDto
{
	public Guid? CurrentVersionId { get; set; }
	public int CurrentVersionNumber => Version;
	public bool IsAttachable => Status == "Active" && CurrentVersionId.HasValue;
	public Guid AcademicYearId { get; set; }
	public string PolicyName { get; set; } = string.Empty;
	public string PolicyCode { get; set; } = string.Empty;
	public string Description { get; set; } = string.Empty;
	public string Status { get; set; } = "Draft";
	public bool IsDefault { get; set; }
	public string PolicyType { get; set; } = "concession";
	public string ValueSource { get; set; } = "RequestEnteredWithinLimits";
	public string CalculationMethod { get; set; } = "Percentage";
	public decimal? PercentageValue { get; set; }
	public decimal? FixedAmount { get; set; }
	public decimal? MaximumPercentage { get; set; }
	public decimal? MaximumFixedAmount { get; set; }
	public string ApplyOn { get; set; } = "AllOutstanding";
	public bool AutoCreateRefund { get; set; }
	public string RoundingMethod { get; set; } = "RoundUp";
	public int Version { get; set; }
	public List<Guid> ApplicableConcessionTypeIds { get; set; } = [];
	public string FeeHeadScope { get; set; } = "EntireFeeStructure";
	public List<Guid> ApplicableFeeHeadIds { get; set; } = [];
	public bool IsUsedInDownstream { get; set; }
	public DateTime CreationTime { get; set; }
	public Guid? CreatorId { get; set; }
	public DateTime? LastModificationTime { get; set; }
	public Guid? LastModifierId { get; set; }
	public string ConcurrencyStamp { get; set; } = string.Empty;
}

public class CreateUpdateConcessionPolicyDto
{
	public int? ExpectedPolicyVersion { get; set; }
	public bool UpdateDraftUses { get; set; }
	public int? ExpectedDraftUseCount { get; set; }
	public bool UpdateExistingUses { get; set; }
	public int? ExpectedPublishedUseCount { get; set; }
	public string? ExistingUsesChangeReason { get; set; }

	public Guid AcademicYearId { get; set; }
	public string PolicyName { get; set; } = string.Empty;
	public string? PolicyCode { get; set; }
	public string? Description { get; set; }
	public string Status { get; set; } = "Draft";
	public bool IsDefault { get; set; }
	public string ValueSource { get; set; } = "RequestEnteredWithinLimits";
	public string CalculationMethod { get; set; } = "Percentage";
	public decimal? PercentageValue { get; set; }
	public decimal? FixedAmount { get; set; }
	public decimal? MaximumPercentage { get; set; }
	public decimal? MaximumFixedAmount { get; set; }
	public string ApplyOn { get; set; } = "AllOutstanding";
	public bool? AutoCreateRefund { get; set; }
	public string RoundingMethod { get; set; } = "RoundUp";
	public List<Guid> ApplicableConcessionTypeIds { get; set; } = [];
	public string FeeHeadScope { get; set; } = "EntireFeeStructure";
	public List<Guid> ApplicableFeeHeadIds { get; set; } = [];
	public string? ChangeReason { get; set; }
	public string? ConcurrencyStamp { get; set; }
}

public class CreateUpdateConcessionPolicyDtoValidator : AbstractValidator<CreateUpdateConcessionPolicyDto>
{
	public CreateUpdateConcessionPolicyDtoValidator()
	{
		RuleFor(x => x.AcademicYearId).NotEmpty();
		RuleFor(x => x.PolicyName).NotEmpty().MinimumLength(3).MaximumLength(128);
		RuleFor(x => x.PolicyCode).MaximumLength(32);
		RuleFor(x => x.Description).MaximumLength(500);
		RuleFor(x => x.ChangeReason).MaximumLength(500);
		RuleFor(x => x.Status).Must(x =>
			string.Equals(x, "Draft", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(x, "Active", StringComparison.OrdinalIgnoreCase))
			.WithMessage("Status must be Draft or Active. Use the archive action for Archived.");
		RuleFor(x => x).Must(x => !x.IsDefault || string.Equals(x.Status, "Active", StringComparison.OrdinalIgnoreCase))
			.WithMessage("Only an Active concession policy can be the default.");
		RuleFor(x => x.ValueSource).Must(x => EnumValue(x, "PolicyFixed", "RequestEnteredWithinLimits"));
		RuleFor(x => x.CalculationMethod).Must(x => EnumValue(x, "Percentage", "FixedAmount", "FullWaiver"));
		RuleFor(x => x.ApplyOn).Must(x => EnumValue(x, "AllOutstanding", "CurrentInstallment", "FutureInstallments", "AllFees"));
		RuleFor(x => x.AutoCreateRefund).Must((input, value) => value != true ||
			string.Equals(input.ApplyOn, "AllFees", StringComparison.OrdinalIgnoreCase))
			.WithMessage("Automatic refunds require a scope that includes paid installments.");
		RuleFor(x => x.RoundingMethod).Must(x => EnumValue(x, "None", "RoundUp", "RoundDown", "NearestRupee"));
		RuleFor(x => x).Must(x => !string.Equals(x.ValueSource, "RequestEnteredWithinLimits", StringComparison.OrdinalIgnoreCase) ||
			!string.Equals(x.CalculationMethod, "FullWaiver", StringComparison.OrdinalIgnoreCase))
			.WithMessage("FullWaiver must use PolicyFixed value source.");
		RuleFor(x => x.PercentageValue).InclusiveBetween(0.01m, 100m)
			.When(x => string.Equals(x.ValueSource, "PolicyFixed", StringComparison.OrdinalIgnoreCase) &&
				string.Equals(x.CalculationMethod, "Percentage", StringComparison.OrdinalIgnoreCase));
		RuleFor(x => x.FixedAmount).GreaterThan(0)
			.When(x => string.Equals(x.ValueSource, "PolicyFixed", StringComparison.OrdinalIgnoreCase) &&
				string.Equals(x.CalculationMethod, "FixedAmount", StringComparison.OrdinalIgnoreCase));
		RuleFor(x => x.MaximumPercentage).NotNull().InclusiveBetween(0.01m, 100m)
			.When(x => string.Equals(x.ValueSource, "RequestEnteredWithinLimits", StringComparison.OrdinalIgnoreCase) &&
				string.Equals(x.CalculationMethod, "Percentage", StringComparison.OrdinalIgnoreCase));
		RuleFor(x => x.MaximumFixedAmount).NotNull().GreaterThan(0)
			.When(x => string.Equals(x.ValueSource, "RequestEnteredWithinLimits", StringComparison.OrdinalIgnoreCase) &&
				string.Equals(x.CalculationMethod, "FixedAmount", StringComparison.OrdinalIgnoreCase));
	}

	private static bool EnumValue(string? value, params string[] allowed) =>
		allowed.Any(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
}

public class ConcessionPolicyImpactDto
{
	public Guid PolicyId { get; set; }
	public string PolicyName { get; set; } = string.Empty;
	public string Status { get; set; } = string.Empty;
	public int CurrentVersion { get; set; }
	public int AttachedFeeStructureCount { get; set; }
	public int StudentAssignmentCount { get; set; }
	public int ConcessionRequestCount { get; set; }
	public bool ChangeReasonRequired { get; set; }
}

public class ConcessionPolicyListRequestDto : PagedAndSortedResultRequestDto
{
	public bool IncludeArchived { get; set; }
	public Guid AcademicYearId { get; set; }
	public string? Status { get; set; }
	public string? Search { get; set; }
	public string? PolicyNameFilter { get; set; }
	public string? PolicyNameOperator { get; set; }
	public string? ValueSource { get; set; }
	public string? CalculationMethod { get; set; }
	public string? ApplyOn { get; set; }
	public string? LimitOperator { get; set; }
	public decimal? LimitValue { get; set; }
	public decimal? LimitMax { get; set; }
	public string? UpdatedAtOperator { get; set; }
	public DateTime? UpdatedAt { get; set; }
	public DateTime? UpdatedAtEnd { get; set; }
}

public class ConcessionPolicyListRequestDtoValidator : AbstractValidator<ConcessionPolicyListRequestDto>
{
	public ConcessionPolicyListRequestDtoValidator()
	{
		RuleFor(x => x.AcademicYearId).NotEmpty();
		RuleFor(x => x.SkipCount).GreaterThanOrEqualTo(0);
		RuleFor(x => x.MaxResultCount).InclusiveBetween(1, 100);
		RuleFor(x => x.Status).Must(x => x is null || EnumValue(x, "Draft", "Active", "Archived"))
			.WithMessage("Status must be Draft, Active, or Archived.");
		RuleFor(x => x.PolicyNameOperator).Must(x => x is null || EnumValue(x, "contains", "equals", "startsWith", "endsWith"));
		RuleFor(x => x.ValueSource).Must(x => x is null || EnumValue(x, "PolicyFixed", "RequestEnteredWithinLimits"));
		RuleFor(x => x.CalculationMethod).Must(x => x is null || EnumValue(x, "Percentage", "FixedAmount", "FullWaiver"));
		RuleFor(x => x.ApplyOn).Must(x => x is null || EnumValue(x, "AllOutstanding", "CurrentInstallment", "FutureInstallments", "AllFees"));
		RuleFor(x => x.LimitOperator).Must(x => x is null || EnumValue(x, "equals", "greaterThan", "lessThan", "between"));
		RuleFor(x => x).Must(x => x.LimitOperator is null ||
			x.LimitValue.HasValue && (!string.Equals(x.LimitOperator, "between", StringComparison.OrdinalIgnoreCase) ||
			x.LimitMax.HasValue && x.LimitMax >= x.LimitValue));
		RuleFor(x => x.UpdatedAtOperator).Must(x => x is null || EnumValue(x, "equals", "after", "before"));
		RuleFor(x => x).Must(x => x.UpdatedAtOperator is null ||
			x.UpdatedAt.HasValue && x.UpdatedAtEnd.HasValue && x.UpdatedAtEnd > x.UpdatedAt);
	}

	private static bool EnumValue(string value, params string[] allowed) =>
		allowed.Any(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
}

public class ConcessionPolicyCloneRequestDto
{
	public string? Name { get; set; }
	public Guid? TargetAcademicYearId { get; set; }
}

public class ConcessionPolicySimulateRequestDto
{
	public decimal EligibleBase { get; set; }
	public string? RequestedBasis { get; set; }
	public decimal? RequestedValue { get; set; }
}

public class ConcessionPolicySimulateResponseDto
{
	public decimal EligibleBase { get; set; }
	public decimal ConcessionAmount { get; set; }
	public decimal NewOutstanding { get; set; }
	public string Explanation { get; set; } = string.Empty;
}

public class ConcessionPolicySimulateRequestDtoValidator : AbstractValidator<ConcessionPolicySimulateRequestDto>
{
	public ConcessionPolicySimulateRequestDtoValidator()
	{
		RuleFor(x => x.EligibleBase).GreaterThan(0);
		RuleFor(x => x.RequestedValue).GreaterThan(0).When(x => x.RequestedValue.HasValue);
		RuleFor(x => x.RequestedBasis).Must(x => x is null ||
			string.Equals(x, "Percentage", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(x, "FixedAmount", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(x, "Flat", StringComparison.OrdinalIgnoreCase));
	}
}
