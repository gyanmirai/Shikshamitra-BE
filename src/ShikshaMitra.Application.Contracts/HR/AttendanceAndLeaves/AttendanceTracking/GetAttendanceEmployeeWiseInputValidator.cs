using FluentValidation;

namespace ShikshaMitra.HR.AttendanceAndLeaves.AttendanceTracking;

public class GetAttendanceEmployeeWiseInputValidator : AbstractValidator<GetAttendanceEmployeeWiseInput>
{
	public GetAttendanceEmployeeWiseInputValidator()
	{
		RuleFor(x => x.EmployeeId).NotEmpty();

		RuleFor(x => x.StartDate)
			.NotEmpty()
			.Must(AttendanceTrackingDate.IsValid)
			.WithMessage("StartDate must be a valid date.");

		RuleFor(x => x.EndDate)
			.NotEmpty()
			.Must(AttendanceTrackingDate.IsValid)
			.WithMessage("EndDate must be a valid date.");

		RuleFor(x => x.Page).InclusiveBetween(1, int.MaxValue);
		RuleFor(x => x.PageSize).InclusiveBetween(10, 100);

		RuleFor(x => x)
			.Must(x => AttendanceTrackingDate.TryParse(x.EndDate, out var endDate) &&
					   AttendanceTrackingDate.TryParse(x.StartDate, out var startDate) &&
					   endDate >= startDate)
			.WithMessage("EndDate must be greater than or equal to StartDate.");

		RuleFor(x => x)
			.Must(x => AttendanceTrackingDate.TryParse(x.EndDate, out var endDate) &&
					   AttendanceTrackingDate.TryParse(x.StartDate, out var startDate) &&
					   (endDate - startDate).Days <= 90)
			.WithMessage("Date range must not exceed 90 days.");
	}
}
