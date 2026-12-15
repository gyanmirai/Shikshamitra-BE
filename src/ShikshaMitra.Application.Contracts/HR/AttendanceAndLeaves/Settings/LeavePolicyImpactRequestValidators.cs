using FluentValidation;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public class LeavePolicyImpactRequestValidator : AbstractValidator<LeavePolicyImpactRequest>
{
	public LeavePolicyImpactRequestValidator()
	{
		RuleFor(x => x.AcademicYearId).NotEmpty();
	}
}

public class LeavePolicyImpactDetailsRequestValidator : AbstractValidator<LeavePolicyImpactDetailsRequest>
{
	public LeavePolicyImpactDetailsRequestValidator()
	{
		RuleFor(x => x.Assessment).NotNull().SetValidator(new LeavePolicyImpactRequestValidator());
	}
}
