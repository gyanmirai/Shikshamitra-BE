using FluentValidation;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public class UpdateLeavePolicyDtoValidator : AbstractValidator<UpdateLeavePolicyDto>
{
	public UpdateLeavePolicyDtoValidator() => Include(new CreateLeavePolicyDtoValidator());
}
