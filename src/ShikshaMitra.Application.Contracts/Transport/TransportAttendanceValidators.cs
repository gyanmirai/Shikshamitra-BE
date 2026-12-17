using FluentValidation;

namespace ShikshaMitra.Transport;

public class TransportAttendanceScopeValidator : AbstractValidator<TransportAttendanceScope>
{
	public TransportAttendanceScopeValidator()
	{
		RuleFor(input => input.AcademicYearId).NotEmpty().WithMessage("Select an academic year.");
		RuleFor(input => input.AcademicMediumId).NotEmpty().WithMessage("Select an academic medium.");
	}
}

public class MarkTransportAttendanceDtoValidator : AbstractValidator<MarkTransportAttendanceDto>
{
	public MarkTransportAttendanceDtoValidator()
	{
		RuleFor(input => input.Version).NotEmpty().MaximumLength(40).WithMessage("Reload the trip before recording attendance.");
		RuleFor(input => input.MemberId).NotEmpty().WithMessage("Select a student on the trip.");
		RuleFor(input => input.StopId).NotNull().WithMessage("Select the current stop.");
		RuleFor(input => input.Action).Must(TransportAttendanceActions.IsSupported).WithMessage("Select an attendance outcome.");
		RuleFor(input => input.Reason).MaximumLength(200).WithMessage("Use 200 characters or fewer.");
		RuleFor(input => input.Reason).NotEmpty().WithMessage("Enter a reason.")
			.When(input => TransportAttendanceActions.RequiresReason(input.Action));
	}
}

public class CloseTransportAttendanceDtoValidator : AbstractValidator<CloseTransportAttendanceDto>
{
	public CloseTransportAttendanceDtoValidator()
	{
		RuleFor(input => input.Version).NotEmpty().MaximumLength(40).WithMessage("Reload the trip before closing it.");
		RuleFor(input => input.BusChecked).Equal(true).WithMessage("Confirm everyone has left the bus before closing the trip.");
	}
}
