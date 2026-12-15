using System;
using FluentValidation;

namespace ShikshaMitra.Transport;

public class RegisterTransportVehicleDto : CreateUpdateTransportVehicleDto
{
	public string? OwnershipType { get; set; }
	public string? TransportProviderName { get; set; }
	public string? RegisteredOwnerName { get; set; }
}

public class RegisterTransportVehicleDtoValidator : AbstractValidator<RegisterTransportVehicleDto>
{
	private const string SchoolOwned = nameof(TransportVehicleOwnershipType.SchoolOwned);
	private const string ThirdParty = nameof(TransportVehicleOwnershipType.ThirdParty);

	public RegisterTransportVehicleDtoValidator()
	{
		RuleFor(x => x.OwnershipType).Must((x, ownership) =>
			ownership is SchoolOwned or ThirdParty ||
			ownership == null && x.TransportProviderName == null && x.RegisteredOwnerName == null)
			.WithMessage("Choose School-owned or Third-party vehicle.");
		RuleFor(x => x.RegistrationNo).NotEmpty().WithMessage("Registration no. is required.")
			.Must((x, value) => Fits(value, x.OwnershipType == null ? 30 : 20))
			.WithMessage(x => x.OwnershipType == null ? "Registration no. cannot exceed 30 characters." : "Registration no. cannot exceed 20 characters.");
		RuleFor(x => x.VehicleNo).NotEmpty().WithMessage("Vehicle no. is required.")
			.Must((x, value) => Fits(value, x.OwnershipType == null ? 30 : 20))
			.WithMessage(x => x.OwnershipType == null ? "Vehicle no. cannot exceed 30 characters." : "Vehicle no. cannot exceed 20 characters.");
		RuleFor(x => x.VehicleTypeId).NotEmpty().WithMessage("Vehicle type is required.");
		RuleFor(x => x.FuelTypeId).NotEmpty().WithMessage("Fuel type is required.");
		RuleFor(x => x.SeatingCapacity).GreaterThan(0).WithMessage("Seating capacity must be greater than zero.");
		RuleFor(x => x.SeatingCapacity).LessThanOrEqualTo(100)
			.When(x => x.OwnershipType != null).WithMessage("Seating capacity cannot exceed 100.");

		RuleFor(x => x.TransportProviderName).NotEmpty().WithMessage("Transport provider is required for a third-party vehicle.")
			.Must(value => Fits(value, 100)).WithMessage("Transport provider cannot exceed 100 characters.")
			.When(x => x.OwnershipType == ThirdParty);
		RuleFor(x => x.RegisteredOwnerName).Must(value => Fits(value, 100)).WithMessage("Registered owner name cannot exceed 100 characters.");
		RuleFor(x => x.Owner).Must(value => Fits(value, 100)).WithMessage("Owner cannot exceed 100 characters.");
		RuleFor(x => x.VehicleName).Must(value => Fits(value, 100)).WithMessage("Vehicle name cannot exceed 100 characters.");
		RuleFor(x => x.VehicleCompany).Must(value => Fits(value, 100)).WithMessage("Vehicle company cannot exceed 100 characters.");
		RuleFor(x => x.Model).Must(value => Fits(value, 100)).WithMessage("Model cannot exceed 100 characters.");
		RuleFor(x => x.YearOfManufacture).Must(value => Fits(value, 4)).WithMessage("Year of manufacture cannot exceed 4 characters.");
		RuleFor(x => x.VehicleColor).Must(value => Fits(value, 50)).WithMessage("Vehicle color cannot exceed 50 characters.");
		RuleFor(x => x.SchoolAssignedNo).Must(value => Fits(value, 50)).WithMessage("School assigned no. cannot exceed 50 characters.");
		RuleFor(x => x.Description).Must(value => Fits(value, 500)).WithMessage("Description cannot exceed 500 characters.");
	}

	private static bool Fits(string? value, int maximumLength) => value == null || value.Trim().Length <= maximumLength;
}
