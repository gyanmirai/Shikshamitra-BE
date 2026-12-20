using FluentValidation;

namespace ShikshaMitra.HR.AttendanceAndLeaves.AttendanceTracking;

public class GetAttendanceDateWiseInputValidator : AbstractValidator<GetAttendanceDateWiseInput>
{
	public GetAttendanceDateWiseInputValidator()
	{
		RuleFor(x => x.AttendanceDate)
			.NotEmpty()
			.Must(AttendanceTrackingDate.IsValid)
			.WithMessage("AttendanceDate must be a valid date.");

		RuleFor(x => x.EducationMediumStageId).NotEmpty();

		RuleFor(x => x.Page).InclusiveBetween(1, int.MaxValue);

		RuleFor(x => x.PageSize).InclusiveBetween(10, 100);
	}
}
