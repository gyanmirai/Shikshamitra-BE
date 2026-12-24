using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.Statutory;

public class ConfigureStatutoryEstablishmentDtoValidator : AbstractValidator<ConfigureStatutoryEstablishmentDto>
{
	public ConfigureStatutoryEstablishmentDtoValidator()
	{
		RuleFor(x => x.JurisdictionCode).Must(PayrollJurisdiction.IsSupported).WithMessage("Choose an Indian state or union territory.");
		RuleFor(x => x.RegistrationNumber).MaximumLength(100);
		RuleFor(x => x.EmployeeCount).GreaterThanOrEqualTo(0);
		RuleFor(x => x.EvidenceReference).MaximumLength(1000);
	}
}

public class UpdatePayrollComponentStatutoryTreatmentsDtoValidator : AbstractValidator<UpdatePayrollComponentStatutoryTreatmentsDto>
{
	public UpdatePayrollComponentStatutoryTreatmentsDtoValidator()
	{
		RuleFor(x => x.Items).NotEmpty();
		RuleFor(x => x.Items)
			.Must(items => items.Select(x => new { x.ComponentId, EffectiveFrom = x.EffectiveFrom.Date }).Distinct().Count() == items.Count)
			.WithMessage("A component can have only one treatment for an effective date.");
		RuleForEach(x => x.Items).ChildRules(item =>
		{
			item.RuleFor(x => x.ComponentId).NotEmpty();
			item.RuleFor(x => x.Treatment).Must(value => Enum.TryParse<StatutoryWageTreatment>(value, true, out _));
			item.RuleFor(x => x.EffectiveFrom).NotEmpty();
			item.RuleFor(x => x.EffectiveTo)
				.GreaterThanOrEqualTo(x => x.EffectiveFrom)
				.When(x => x.EffectiveTo.HasValue);
		});
	}
}

public class UpdateEmployeeStatutoryEnrollmentDtoValidator : AbstractValidator<UpdateEmployeeStatutoryEnrollmentDto>
{
	public UpdateEmployeeStatutoryEnrollmentDtoValidator()
	{
		RuleFor(x => x.Status).Must(value => Enum.TryParse<EmployeeStatutoryEnrollmentStatus>(value, true, out _));
		RuleFor(x => x.WageCeilingCategory).Must(value => Enum.TryParse<StatutoryWageCeilingCategory>(value, true, out _));
		RuleFor(x => x.StatusReason).MaximumLength(500);
		RuleFor(x => x.DisabilityEvidenceReference).MaximumLength(1000);
		RuleFor(x => x.CoveredTo).GreaterThanOrEqualTo(x => x.CoveredFrom!.Value).When(x => x.CoveredFrom.HasValue && x.CoveredTo.HasValue);
		RuleFor(x => x.EmployerShareReliefFrom).NotNull().When(x => x.EmployerShareReliefEligible);
		RuleFor(x => x.DisabilityEvidenceReference).NotEmpty().When(x => x.EmployerShareReliefEligible);
		RuleFor(x => x.WageCeilingCategory)
			.Equal(nameof(StatutoryWageCeilingCategory.PersonWithDisability))
			.When(x => x.EmployerShareReliefEligible)
			.WithMessage("Employer share relief requires the person with disability wage ceiling category.");
		RuleFor(x => x.EmployerShareReliefTo)
			.GreaterThanOrEqualTo(x => x.EmployerShareReliefFrom!.Value)
			.When(x => x.EmployerShareReliefFrom.HasValue && x.EmployerShareReliefTo.HasValue);
	}
}

public class CreateStatutoryOverrideDtoValidator : AbstractValidator<CreateStatutoryOverrideDto>
{
	public CreateStatutoryOverrideDtoValidator()
	{
		RuleFor(x => x.EffectiveFrom).Must(value => value.Day == 1)
			.WithMessage("Start month must begin on the first day of the month.");
		RuleFor(x => x.EffectiveTo).Must(value => value.Day == DateTime.DaysInMonth(value.Year, value.Month))
			.WithMessage("End month must end on the last day of the month.");
		RuleFor(x => x.OverrideType).Must(value => Enum.TryParse<StatutoryOverrideType>(value, true, out _));
		RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
		RuleFor(x => x.EvidenceReference).MaximumLength(1000);
		RuleFor(x => x.EffectiveTo).GreaterThanOrEqualTo(x => x.EffectiveFrom);
		RuleFor(x => x.Amount).GreaterThanOrEqualTo(0m).When(x => x.Amount.HasValue);
	}
}

public class StatutoryImpactPreviewRequestDtoValidator : AbstractValidator<StatutoryImpactPreviewRequestDto>
{
	private static readonly string[] CoverageValues = ["all", "covered", "notCovered"];
	private static readonly string[] ReadinessValues = ["all", "ready", "needsAttention"];
	private static readonly string[] SortValues =
	[
		"employeeName", "employeeIdentifier", "statutoryWages", "employeeContribution",
		"employerContribution", "readiness"
	];

	public StatutoryImpactPreviewRequestDtoValidator()
	{
		RuleFor(x => x.MonthYear).Matches("^(0[1-9]|1[0-2])-\\d{4}$");
		RuleFor(x => x.Search).MaximumLength(100);
		RuleFor(x => x.Coverage).Must(value => CoverageValues.Contains(value));
		RuleFor(x => x.Readiness).Must(value => ReadinessValues.Contains(value));
		RuleFor(x => x.Page).GreaterThanOrEqualTo(0);
		RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
		RuleFor(x => x.SortBy).Must(value => SortValues.Contains(value));
		RuleFor(x => x.SortDirection).Must(value => value is "asc" or "desc");
		RuleForEach(x => x.EnrollmentStatuses)
			.Must(value => Enum.TryParse<EmployeeStatutoryEnrollmentStatus>(value, true, out _));
	}
}

public class ActivateStatutorySchemeDtoValidator : AbstractValidator<ActivateStatutorySchemeDto>
{
	public ActivateStatutorySchemeDtoValidator()
	{
		RuleFor(x => x.MonthYear).Matches("^(0[1-9]|1[0-2])-\\d{4}$");
		RuleFor(x => x.PreviewFingerprint).NotEmpty().Matches("^[A-F0-9]{64}$");
	}
}
