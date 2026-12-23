using FluentValidation;

namespace ShikshaMitra.HR.Payroll.Settings;

public class CreateUpdatePayElementDtoValidator : AbstractValidator<CreateUpdatePayElementDto>
{
	public CreateUpdatePayElementDtoValidator()
	{
		RuleFor(x => x.Code).NotEmpty().MaximumLength(50);
		RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
		RuleFor(x => x.Type).IsInEnum();
		When(x => x.Dependent != null, () =>
		{
			RuleFor(x => x.Dependent!.Amount).PrecisionScale(18, 2, true);
			RuleFor(x => x.Dependent!.Percentage).PrecisionScale(18, 6, true);
			RuleFor(x => x.Dependent!).Must(x => x.Amount == null || x.Percentage == null)
				.WithMessage("Set either a percentage or an amount.");
		});
	}
}
