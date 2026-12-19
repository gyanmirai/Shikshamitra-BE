using FluentValidation;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Employees;

public class CreateEmployeeBasicInfoDtoValidator : EmployeeBasicInfoValidator<CreateEmployeeBasicInfoDto>
{
	public CreateEmployeeBasicInfoDtoValidator(IClock clock)
	{
		RuleFor(x => x.FirstName)
			.NotEmpty()
			.MaximumLength(256)
			.Matches(@"^[a-zA-Z\s\.\-']+$");

		RuleFor(x => x.LastName)
			.MaximumLength(256)
			.Matches(@"^[a-zA-Z\s\.\-']+$")
			.When(x => !string.IsNullOrEmpty(x.LastName));

		RuleFor(x => x.MiddleName)
			.MaximumLength(256)
			.Matches(@"^[a-zA-Z\s\.\-']+$")
			.When(x => !string.IsNullOrEmpty(x.MiddleName));

		AddSharedRules(clock);
		RuleFor(x => x.EmployeeGroup)
			.NotNull().WithMessage("Staff group is required.")
			.IsInEnum().WithMessage("Staff group is invalid.");
		RuleFor(x => x.PinCode).MaximumLength(20);
	}
}
