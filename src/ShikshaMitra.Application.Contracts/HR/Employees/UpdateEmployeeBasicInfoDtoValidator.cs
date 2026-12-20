using FluentValidation;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Employees;

public class UpdateEmployeeBasicInfoDtoValidator : EmployeeBasicInfoValidator<UpdateEmployeeBasicInfoDto>
{
	public UpdateEmployeeBasicInfoDtoValidator(IClock clock)
	{
		RuleFor(x => x.FirstName).MaximumLength(256);
		RuleFor(x => x.LastName).MaximumLength(256);
		RuleFor(x => x.MiddleName).MaximumLength(256);
		AddSharedRules(clock);
		RuleFor(x => x.PinCode)
			.MaximumLength(20)
			.Matches(@"^[0-9]{6,10}$")
			.When(x => !string.IsNullOrEmpty(x.PinCode));
	}
}
