using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Templates;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.Statutory;

internal static class EsiStatutoryPresentation
{
	public static StatutoryIssueDto CreateIssue(string code, int affectedEmployeeCount = 0) => code switch
	{
		"ESI_APPLY_DISABLED" or "ESI_NUMBER_MISSING" or "ESI_BASIS_RECONCILIATION_DIFFERENCE" or "ESI_STATUTORY_ASSESSMENT_UNAVAILABLE" => new StatutoryIssueDto { Code = code, Severity = "warning", Title = code == "ESI_APPLY_DISABLED" ? "ESIC turned off" : code == "ESI_NUMBER_MISSING" ? "ESIC number missing" : "Statutory reconciliation", Message = code == "ESI_NUMBER_MISSING" ? "ESIC contributions apply when eligible. Add the insurance number when available." : code == "ESI_APPLY_DISABLED" ? "No ESIC contribution will apply. Review the recorded reason." : "The selected deduction basis differs from the statutory wage assessment. Review the saved evidence.", ResolutionTarget = "employeeEnrollment", AffectedEmployeeCount = affectedEmployeeCount },
		EsiStatutoryCalculator.RateOverrideIssue => new StatutoryIssueDto { Code = code, Severity = "warning", Title = "Administrator rate override", Message = "The documented school rates differ from the statutory reference. Review the recorded reason and evidence.", ResolutionTarget = "general", AffectedEmployeeCount = affectedEmployeeCount },
		EsiStatutoryCalculator.BasicComponentIssue => Create(code, "Review salary component", "Select an active recurring earning component present exactly once in the salary structure.", "earningClassifications", affectedEmployeeCount),
		EsiStatutoryCalculator.EstablishmentInactiveIssue => Create(code, "Complete establishment details",
			"Add the ESI registration and coverage dates before activation.", "establishment", affectedEmployeeCount),
		EsiStatutoryCalculator.WageClassificationIssue => Create(code, "Classify earning components",
			"Every active earning must have an ESI wage treatment.", "earningClassifications", affectedEmployeeCount),
		EsiStatutoryCalculator.EnrollmentReviewIssue => Create(code, "Review staff coverage",
			"Confirm whether the affected staff are covered by ESI.", "employeeEnrollment", affectedEmployeeCount),
		EsiStatutoryCalculator.InsuranceNumberIssue => Create(code, "Add ESI insurance numbers",
			"Add an insurance number or mark registration as pending.", "employeeEnrollment", affectedEmployeeCount),
		EsiStatutoryCalculator.DisabilityReliefEvidenceIssue => Create(code, "Complete PwD relief evidence",
			"Add valid relief dates and disability evidence, or turn off employer-share relief.",
			"employeeEnrollment", affectedEmployeeCount),
		IssueCodes.CompensationRevisionRequired => Create(code, "Set up staff salaries",
			"The affected staff need an effective salary setup for this payroll month.",
			"compensationRevision", affectedEmployeeCount),
		_ => Create(code, "Review payroll setup",
			"Resolve this payroll setup issue before activating ESI.", "general", affectedEmployeeCount)
	};

	public static string GetCoverageDecisionLabel(string code) => code switch
	{
		"ESTABLISHMENT_INACTIVE" => "Establishment setup incomplete",
		"WAGE_CLASSIFICATION_REQUIRED" => "Earning classification required",
		"FORCE_NOT_COVERED_OVERRIDE" => "Not covered by approved exception",
		"FORCE_COVERED_OVERRIDE" => "Covered by approved exception",
		"CONTRIBUTION_PERIOD_CONTINUATION" => "Covered until the contribution period ends",
		"WITHIN_WAGE_CEILING" => "Within the ESI wage ceiling",
		"ABOVE_WAGE_CEILING" => "Above the ESI wage ceiling",
		IssueCodes.CompensationRevisionRequired => "Compensation revision required",
		_ => "Coverage needs review"
	};

	private static StatutoryIssueDto Create(
		string code,
		string title,
		string message,
		string resolutionTarget,
		int affectedEmployeeCount) => new()
		{
			Code = code,
			Title = title,
			Message = message,
			ResolutionTarget = resolutionTarget,
			AffectedEmployeeCount = affectedEmployeeCount
		};
}
