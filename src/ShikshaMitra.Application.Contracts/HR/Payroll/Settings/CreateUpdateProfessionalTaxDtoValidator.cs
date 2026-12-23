using FluentValidation;

namespace ShikshaMitra.HR.Payroll.Settings;

public class CreateUpdateProfessionalTaxDtoValidator : AbstractValidator<CreateUpdateProfessionalTaxDto>
{
	public CreateUpdateProfessionalTaxDtoValidator()
	{
		RuleFor(x => x.JurisdictionCode).Must(PayrollJurisdiction.IsSupported).WithMessage("Choose an Indian state or union territory.");
		RuleFor(x => x.EffectiveFrom).NotEmpty();
		RuleFor(x => x.EffectiveTo).GreaterThanOrEqualTo(x => x.EffectiveFrom).When(x => x.EffectiveTo.HasValue);
		RuleFor(x => x.FromSalary).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
		RuleFor(x => x.ToSalary).PrecisionScale(18, 2, true).GreaterThanOrEqualTo(x => x.FromSalary).When(x => x.ToSalary.HasValue);
		RuleFor(x => x.TaxAmount).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
	}
}
