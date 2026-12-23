using System;
using ShikshaMitra.HR.Payroll.Statutory;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.Templates;

public class PreviewSalaryTemplateRequestDtoValidator : AbstractValidator<PreviewSalaryTemplateRequestDto>
{
	public PreviewSalaryTemplateRequestDtoValidator()
	{
		RuleFor(x => x.StatutoryProfile).Must(PayrollJurisdiction.IsSupported).WithMessage("Choose an Indian state or union territory.");
		RuleFor(x => x.SalaryBasis).Must(x => x is "GROSS" or "EMPLOYER_COST");
		RuleFor(x => x.MonthlyAmount).GreaterThan(0m).LessThanOrEqualTo(100_000_000m)
			.PrecisionScale(18, 2, true).WithMessage("Use up to two decimal places for the monthly amount.");
		RuleFor(x => x.EffectiveMonth).Must(x => x.Year >= 1900 && x.Day == 1);
		RuleFor(x => x.Rules).NotEmpty();
		RuleForEach(x => x.Rules).SetValidator(new SalaryTemplateRuleDtoValidator());
	}
}

public class SaveSalaryTemplateDtoValidator : AbstractValidator<SaveSalaryTemplateDto>
{
	public SaveSalaryTemplateDtoValidator()
	{
		RuleFor(x => x.StatutoryProfile).Must(PayrollJurisdiction.IsSupported).WithMessage("Choose an Indian state or union territory.");
		RuleFor(x => x.Name).NotEmpty().MaximumLength(160);
		RuleFor(x => x.Description).MaximumLength(500);
		RuleFor(x => x.DefaultSalaryBasis).Must(BeSalaryBasis);
		RuleFor(x => x.DefaultPfRuleId).NotEmpty().When(x => x.DefaultPfApplicable)
			.WithMessage("Choose an effective PF rule when PF applies by default.");
		RuleFor(x => x.IdempotencyKey).NotEmpty().MaximumLength(100);
		RuleForEach(x => x.Rules).SetValidator(new SalaryTemplateRuleDtoValidator());
	}

	private static bool BeSalaryBasis(string value) => value is "GROSS" or "EMPLOYER_COST";
	private static bool BeProtectionPolicy(string value) => Enum.TryParse<CompensationProtectionPolicy>(Normalize(value), true, out _);
	private static string Normalize(string? value) => value?.Replace("_", string.Empty).Replace("-", string.Empty) ?? string.Empty;
}

public class SalaryTemplateRuleDtoValidator : AbstractValidator<SalaryTemplateRuleDto>
{
	public SalaryTemplateRuleDtoValidator()
	{
		RuleFor(x => x.Code).MaximumLength(64).Matches("^[A-Z][A-Z0-9_]*$")
			.When(x => !string.IsNullOrWhiteSpace(x.Code));
		RuleFor(x => x.ComponentId).NotEmpty();
		RuleFor(x => x.LineKind).NotEmpty().Must(BeLineKind).WithMessage("LineKind must be EARNING or DEDUCTION.");
		RuleFor(x => x.FormulaType).NotEmpty().Must(BeFormulaType).WithMessage("FormulaType is invalid.");
		RuleFor(x => x.SemanticType).NotEmpty().Must(BeSemanticType).WithMessage("SemanticType is invalid.");
		RuleFor(x => x.DisplayOrder).GreaterThanOrEqualTo(0);
	}

	private static bool BeLineKind(string value) => Enum.TryParse<SalaryTemplateLineKind>(Normalize(value), true, out _);
	private static bool BeFormulaType(string value) => Enum.TryParse<SalaryTemplateFormulaType>(Normalize(value), true, out _);
	private static bool BeSemanticType(string value) => Enum.TryParse<PayrollComponentSemanticType>(Normalize(value), true, out _);
	private static string Normalize(string? value) => value?.Replace("_", string.Empty).Replace("-", string.Empty) ?? string.Empty;
}

public class SalaryRuleOverrideDtoValidator : AbstractValidator<SalaryRuleOverrideDto>
{
	public SalaryRuleOverrideDtoValidator()
	{
		RuleFor(x => x.ComponentId).NotEmpty();
		RuleFor(x => x.FormulaType).NotEmpty();
	}
}

public class CalculateSalaryTemplateRequestDtoValidator : AbstractValidator<CalculateSalaryTemplateRequestDto>
{
	public CalculateSalaryTemplateRequestDtoValidator()
	{
		RuleFor(x => x.SalaryBasis).Must(x => x is "GROSS" or "EMPLOYER_COST");
		RuleFor(x => x.MonthlyAmount).GreaterThan(0m).LessThanOrEqualTo(100_000_000m)
			.PrecisionScale(18, 2, true).WithMessage("Use up to two decimal places for the monthly amount.");
		RuleFor(x => x.EffectiveMonth).Must(x => x.Day == 1).WithMessage("EffectiveMonth must be the first day of a month.");
		RuleFor(x => x.StatutoryProfile).Must(PayrollJurisdiction.IsSupported).WithMessage("Choose an Indian state or union territory.");
		RuleFor(x => x.CustomizationReason).NotEmpty().MaximumLength(500).When(x => x.Overrides.Count > 0);
		RuleForEach(x => x.Overrides).SetValidator(new SalaryRuleOverrideDtoValidator());
	}
}
