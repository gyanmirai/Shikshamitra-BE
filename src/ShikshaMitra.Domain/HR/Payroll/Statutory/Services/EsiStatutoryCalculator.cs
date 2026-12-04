using System;
using System.Collections.Generic;
using System.Linq;

namespace ShikshaMitra.HR.Payroll.Statutory;

public static partial class EsiStatutoryCalculator
{
	public const string BasicComponentIssue = "ESI_COMPONENT_REQUIRED";
	public const string RateOverrideIssue = "ESI_RATE_OVERRIDE";
	public const string EstablishmentInactiveIssue = "ESI_ESTABLISHMENT_INACTIVE";
	public const string WageClassificationIssue = "ESI_WAGE_CLASSIFICATION_REQUIRED";
	public const string EnrollmentReviewIssue = "ESI_ENROLLMENT_REVIEW_REQUIRED";
	public const string InsuranceNumberIssue = "ESI_INSURANCE_NUMBER_REQUIRED";
	public const string DisabilityReliefEvidenceIssue = "ESI_PWD_RELIEF_EVIDENCE_REQUIRED";

	public static EsiStatutoryCalculationResult Calculate(
		DateTime payrollMonth, StatutoryRuleVersion rule, StatutoryEstablishment? establishment,
		EmployeeStatutoryEnrollment? enrollment, IReadOnlyList<StatutoryWageLine> wageLines,
		IReadOnlyList<StatutoryOverride>? overrides = null, bool assumeEstablishmentActive = false,
		IReadOnlyList<StatutoryWageLine>? coverageWageLines = null, EsiCalculationSettings? calculationSettings = null,
		PayrollStatutoryProfile? payrollProfile = null)
	{
		var result = CalculateAssessment(payrollMonth, rule, establishment, enrollment, wageLines, overrides,
			assumeEstablishmentActive, coverageWageLines, calculationSettings);
		if (payrollProfile == null) return result;
		var application = PayrollSchemeApplication.Decide("ESI", payrollProfile.ApplyEsic, payrollProfile.EsicInsuranceNumber,
			result.IsCovered, result.EmployeeContribution, result.EmployerContribution, payrollProfile.EsicDisabledReason) with { ContributionWages = result.StatutoryWages };
		var issues = result.IssueCodes.Where(x => x != InsuranceNumberIssue).ToList();
		if (application.WarningCode != null) issues.Add(application.WarningCode);
		return result with { Application = application, EmployeeContribution = application.AppliedEmployeeAmount,
			EmployerContribution = application.AppliedEmployerAmount,
			GovernmentContribution = application.Apply && application.Eligible ? result.GovernmentContribution : 0m,
			IssueCodes = issues };
	}

	private static (decimal TotalRemuneration, decimal IncludedWages, decimal SpecifiedExclusions,
		decimal ExclusionAddBack, decimal InKindWages, decimal StatutoryWages) CalculateWages(
		StatutoryRuleVersion rule, IReadOnlyList<StatutoryWageLine> wageLines)
	{
		var totalRemuneration = RoundMoney(wageLines.Sum(x => x.Amount));
		var includedWages = RoundMoney(wageLines.Where(x => x.Treatment == StatutoryWageTreatment.Included).Sum(x => x.Amount));
		var specifiedExclusions = RoundMoney(wageLines.Where(x => x.Treatment == StatutoryWageTreatment.SpecifiedExclusion).Sum(x => x.Amount));
		var rawInKind = wageLines.Where(x => x.Treatment == StatutoryWageTreatment.InKind).Sum(x => x.Amount);
		var inKindWages = RoundMoney(Math.Min(rawInKind, totalRemuneration * rule.InKindCapPercentage / 100m));
		var exclusionAddBack = RoundMoney(Math.Max(0m, specifiedExclusions - totalRemuneration * rule.ExclusionCapPercentage / 100m));
		return (totalRemuneration, includedWages, specifiedExclusions, exclusionAddBack, inKindWages,
			RoundMoney(includedWages + exclusionAddBack + inKindWages));
	}

	private static IReadOnlyList<UnclassifiedEsiEarning> MissingClassifications(IEnumerable<StatutoryWageLine> lines) =>
		lines.Where(x => x.Treatment == StatutoryWageTreatment.Unclassified)
			.DistinctBy(x => x.ComponentId).Select(x => new UnclassifiedEsiEarning(x.ComponentId, x.Name)).ToList();

	private static EsiStatutoryCalculationResult Empty(
		string decision,
		decimal wageCeiling,
		DateTime periodStart,
		DateTime periodEnd,
		IReadOnlyList<string> issueCodes,
		bool canCalculate = false) =>
		new(false, canCalculate, decision, 0m, 0m, 0m, 0m, 0m, 0m, wageCeiling, 0m, 0m, 0m,
			periodStart, periodEnd, issueCodes);

	public static (DateTime Start, DateTime End) GetContributionPeriod(DateTime date) =>
		date.Month is >= 4 and <= 9
			? (new DateTime(date.Year, 4, 1), new DateTime(date.Year, 9, 30))
			: date.Month is >= 10 and <= 12
				? (new DateTime(date.Year, 10, 1), new DateTime(date.Year + 1, 3, 31))
				: (new DateTime(date.Year - 1, 10, 1), new DateTime(date.Year, 3, 31));

	private static IReadOnlyList<StatutoryWageLine> ResolveWages(IReadOnlyList<StatutoryWageLine> lines, string basis, Guid? componentId) =>
		basis switch
		{
			"COMPONENT" => lines.Where(x => !x.IsAdditional && x.ComponentId == componentId).Select(x => x with { Treatment = StatutoryWageTreatment.Included }).ToList(),
			"GROSS" => lines.Where(x => !x.IsAdditional).Select(x => x with { Treatment = StatutoryWageTreatment.Included }).ToList(),
			_ => lines
		};

	private static decimal ApplyRounding(decimal value, StatutoryRoundingPolicy policy) => policy switch
	{
		StatutoryRoundingPolicy.NextHigherRupee => Math.Ceiling(value),
		_ => RoundMoney(value)
	};

	private static decimal RoundMoney(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
