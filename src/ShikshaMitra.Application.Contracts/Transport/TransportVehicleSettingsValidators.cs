using FluentValidation;

namespace ShikshaMitra.Transport;

public class CreateUpdateTransportVehicleTypeDtoValidator : AbstractValidator<CreateUpdateTransportVehicleTypeDto>
{
	public CreateUpdateTransportVehicleTypeDtoValidator()
	{
		RuleFor(input => input.Name).Cascade(CascadeMode.Stop).NotEmpty()
			.Must(name => name.Trim().Length <= 100).WithMessage("Enter a name of at most 100 characters.");
		RuleFor(input => input.Description).Must(description => description == null || description.Trim().Length <= 500)
			.WithMessage("Enter a description of at most 500 characters.");
	}
}

public class CreateUpdateTransportFuelTypeDtoValidator : AbstractValidator<CreateUpdateTransportFuelTypeDto>
{
	public CreateUpdateTransportFuelTypeDtoValidator()
	{
		RuleFor(input => input.Name).Cascade(CascadeMode.Stop).NotEmpty()
			.Must(name => name.Trim().Length <= 100).WithMessage("Enter a name of at most 100 characters.");
		RuleFor(input => input.Description).Must(description => description == null || description.Trim().Length <= 500)
			.WithMessage("Enter a description of at most 500 characters.");
	}
}

public class CreateUpdateTransportServiceTypeDtoValidator : AbstractValidator<CreateUpdateTransportServiceTypeDto>
{
	public CreateUpdateTransportServiceTypeDtoValidator()
	{
		RuleFor(input => input.Name).Cascade(CascadeMode.Stop).NotEmpty()
			.Must(name => name.Trim().Length <= 100).WithMessage("Enter a name of at most 100 characters.");
		RuleFor(input => input.Description).Must(description => description == null || description.Trim().Length <= 500)
			.WithMessage("Enter a description of at most 500 characters.");
		RuleFor(input => input.DefaultServiceIntervalDays).GreaterThan(0)
			.WithMessage("Enter a service interval of at least one day.");
	}
}
