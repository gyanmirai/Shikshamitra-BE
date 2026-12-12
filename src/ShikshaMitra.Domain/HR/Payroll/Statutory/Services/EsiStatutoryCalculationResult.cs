using System;
using System.Collections.Generic;
using System.Linq;

namespace ShikshaMitra.HR.Payroll.Statutory;

public sealed record StatutoryWageLine(
	Guid ComponentId,
	string Name,
	decimal Amount,
	StatutoryWageTreatment Treatment, bool IsAdditional = false, bool IsBasic = false);

public sealed record UnclassifiedEsiEarning(Guid ComponentId, string Name);

public sealed record EsiStatutoryCalculationResult(
	bool IsCovered,
	bool CanCalculate,
	string CoverageDecision,
	decimal TotalRemuneration,
	decimal IncludedWages,
	decimal SpecifiedExclusions,
	decimal ExclusionAddBack,
	decimal InKindWages,
	decimal StatutoryWages,
	decimal WageCeiling,
	decimal EmployeeContribution,
	decimal EmployerContribution,
	decimal GovernmentContribution,
	DateTime ContributionPeriodStart,
	DateTime ContributionPeriodEnd,
	IReadOnlyList<string> IssueCodes)
{
	public decimal? ReferenceStatutoryWages { get; init; }
	public PayrollSchemeApplication? Application { get; init; }
	public decimal EligibilityWages { get; init; }
	public decimal EmployeePercentage { get; init; }
	public bool EmployeeShareExempt { get; init; }
	public decimal EmployerPercentage { get; init; }
	public EsiCalculationSettings CalculationSettings { get; init; } = new();
	public IReadOnlyList<UnclassifiedEsiEarning> UnclassifiedEarnings { get; init; } = [];
}
