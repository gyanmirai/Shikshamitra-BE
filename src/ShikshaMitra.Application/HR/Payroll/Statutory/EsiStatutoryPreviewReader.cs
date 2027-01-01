using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Templates;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.Statutory;

public sealed partial class EsiStatutoryPreviewReader(
	EsiPayrollConfigurationResolver configurationResolver,
	Lazy<EsiEnrollmentResolver> enrollmentResolver,
	Lazy<PayrollWageTreatmentReader> treatmentReader,
	IPayrollStatutoryReadStore store,
	Lazy<PayrollCompensationRevisionResolver> compensationRevisionResolver,
	Lazy<PayrollScopedEmployeeResolver> scopedEmployeeResolver,
	IClock clock,
	Lazy<EmployeeStatutoryProfileResolver> profileResolver,
	Lazy<EsiPolicyResolver> policyResolver,
	Lazy<PayrollEsiPolicyCompensationRecalculator> esiCompensation) : ITransientDependency
{
	internal async Task<EsiAttentionDto> GetAttentionAsync(DateTime payrollMonth)
	{
		var inputs = await ReadInputsAsync(payrollMonth, draft: null, includeDetails: false);
		if (inputs == null) return new(0, false);

		var count = 0;
		var issues = new HashSet<string>(SchoolIssues(inputs), StringComparer.Ordinal);
		foreach (var employeeId in inputs.EmployeeIds)
		{
			var salary = inputs.SalaryFor(employeeId);
			if (salary == null)
			{
				count++;
				issues.Add(IssueCodes.CompensationRevisionRequired);
				continue;
			}
			if (salary.Revision.EsiManagementMode == EsiManagement.External) continue;
			var codes = inputs.Calculate(employeeId, salary).Result.IssueCodes;
			if (codes.Count == 0) continue;
			count++;
			issues.UnionWith(codes);
		}
		return new(count, issues.Select(code => EsiStatutoryPresentation.CreateIssue(code))
			.Any(issue => issue.Severity != "warning" && issue.ResolutionTarget == "earningClassifications"));
	}

	public async Task<EsiStatutoryPreviewCalculation> CalculateAsync(string monthYear, EsiConfigurationDraftDto? draft = null)
	{
		var payrollMonth = DateTime.ParseExact(monthYear, "MM-yyyy", CultureInfo.InvariantCulture);
		var inputs = await ReadInputsAsync(payrollMonth, draft, includeDetails: true);
		if (inputs == null)
			return new EsiStatutoryPreviewCalculation(monthYear, [], new StatutoryImpactSummaryDto { CanActivate = true },
				clock.Now.ToUniversalTime(), "DISABLED");
		var items = new List<EmployeeStatutoryImpactDto>();

		foreach (var employee in inputs.Employees.OrderBy(x => x.EmployeeName).ThenBy(x => x.EmployeeCode))
		{
			var enrollment = inputs.Enrollments.GetValueOrDefault(employee.Id);
			var compensationResolution = inputs.SalaryFor(employee.Id);
			if (compensationResolution == null)
			{
				items.Add(new EmployeeStatutoryImpactDto
				{
					EmployeeId = employee.Id,
					EmployeeIdentifier = employee.EmployeeCode ?? string.Empty,
					EmployeeName = employee.EmployeeName,
					CoverageDecisionCode = IssueCodes.CompensationRevisionRequired,
					CoverageDecisionLabel = EsiStatutoryPresentation.GetCoverageDecisionLabel(
						IssueCodes.CompensationRevisionRequired),
					EnrollmentStatus = (enrollment?.Status ?? EmployeeStatutoryEnrollmentStatus.PendingReview).ToString(),
					WageCeilingCategory = (enrollment?.WageCeilingCategory ?? StatutoryWageCeilingCategory.Standard).ToString(),
					InsuranceNumber = enrollment?.InsuranceNumber,
					ContributionPeriodEnd = enrollment?.ContributionPeriodEnd,
					Issues = [EsiStatutoryPresentation.CreateIssue(IssueCodes.CompensationRevisionRequired)]
				});
				continue;
			}

			if (compensationResolution.Revision.EsiManagementMode == EsiManagement.External)
			{
				items.Add(new EmployeeStatutoryImpactDto { EmployeeId = employee.Id, EmployeeIdentifier = employee.EmployeeCode ?? "",
					EmployeeName = employee.EmployeeName, CanCalculate = true, CoverageDecisionCode = "EXTERNALLY_MANAGED", CoverageDecisionLabel = "Handled outside ShikshaMitra" });
				continue;
			}
			var (calculation, employeeSettings) = inputs.Calculate(employee.Id, compensationResolution);
			items.Add(new EmployeeStatutoryImpactDto
			{
				EmployeeId = employee.Id,
				EmployeeIdentifier = employee.EmployeeCode ?? string.Empty,
				EmployeeName = employee.EmployeeName,
				IsCovered = calculation.IsCovered,
				CanCalculate = calculation.CanCalculate,
				CoverageDecisionCode = calculation.CoverageDecision,
				CoverageDecisionLabel = EsiStatutoryPresentation.GetCoverageDecisionLabel(calculation.CoverageDecision),
				StatutoryWages = calculation.StatutoryWages,
				EligibilityWages = calculation.EligibilityWages,
				EmployeePercentage = calculation.EmployeePercentage,
				EmployerPercentage = calculation.EmployerPercentage,
				CalculationSettings = employeeSettings,
				WageCeiling = calculation.WageCeiling,
				EmployeeContribution = calculation.EmployeeContribution,
				EmployerContribution = calculation.EmployerContribution,
				GovernmentContribution = calculation.GovernmentContribution,
				EnrollmentStatus = (enrollment?.Status ?? EmployeeStatutoryEnrollmentStatus.PendingReview).ToString(),
				WageCeilingCategory = (enrollment?.WageCeilingCategory ?? StatutoryWageCeilingCategory.Standard).ToString(),
				InsuranceNumber = enrollment?.InsuranceNumber,
				ContributionPeriodEnd = calculation.ContributionPeriodEnd,
				Issues = calculation.IssueCodes.Select(EsiStatutoryPresentation.CreateIssue).ToList()
			});
		}

		var summary = BuildImpactSummary(items, inputs);
		var inputEvidence = BuildInputEvidence(inputs.CalculationSettings, inputs.Policies, inputs.Employees,
			inputs.ActiveEarnings, inputs.Compensation, inputs.Enrollments, inputs.Overrides);
		var previewFingerprint = BuildFingerprint(monthYear, inputs.Establishment, inputs.EffectiveTreatments, items, summary, inputEvidence);
		return new EsiStatutoryPreviewCalculation(
			monthYear, items, summary, clock.Now.ToUniversalTime(), previewFingerprint);
	}
}

public sealed record EsiStatutoryPreviewCalculation(
	string MonthYear,
	List<EmployeeStatutoryImpactDto> Items,
	StatutoryImpactSummaryDto Summary,
	DateTime GeneratedAtUtc,
	string PreviewFingerprint);
