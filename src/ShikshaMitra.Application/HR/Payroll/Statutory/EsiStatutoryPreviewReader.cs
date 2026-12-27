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

public sealed partial class EsiStatutoryPreviewReader(
	EsiPayrollConfigurationResolver configurationResolver,
	Lazy<EsiEnrollmentResolver> enrollmentResolver,
	Lazy<IRepository<PayrollComponentStatutoryTreatment, Guid>> treatmentRepository,
	Lazy<IRepository<StatutoryOverride, Guid>> overrideRepository,
	Lazy<IEmployeePayrollComponentRepository> payrollComponentRepository,
	Lazy<IEarningComponentRepository> earningComponentRepository,
	Lazy<PayrollCompensationRevisionResolver> compensationRevisionResolver,
	Lazy<PayrollScopedEmployeeResolver> scopedEmployeeResolver,
	IClock clock,
	Lazy<EmployeeStatutoryProfileResolver> profileResolver,
	Lazy<EsiPolicyResolver> policyResolver,
	Lazy<PayrollEsiPolicyCompensationRecalculator> esiCompensation) : ITransientDependency
{

	public async Task<EsiStatutoryPreviewCalculation> CalculateAsync(string monthYear, EsiConfigurationDraftDto? draft = null)
	{
		var payrollMonth = DateTime.ParseExact(monthYear, "MM-yyyy", CultureInfo.InvariantCulture);
		var savedConfiguration = await configurationResolver.ResolveAsync(payrollMonth);
		var configuration = draft == null ? savedConfiguration
			: new EsiPayrollConfiguration(Guid.Empty, null, payrollMonth, draft.Enabled, draft.RegistrationNumber,
				draft.CoveredSince, "PREVIEW", calculationSettings: draft.CalculationSettings);
		var establishment = configuration?.ToCalculationEstablishment();
		if (establishment == null)
			return new EsiStatutoryPreviewCalculation(monthYear, [], new StatutoryImpactSummaryDto { CanActivate = true },
				clock.Now.ToUniversalTime(), "DISABLED");
		var monthEnd = new DateTime(payrollMonth.Year, payrollMonth.Month, 1).AddMonths(1).AddDays(-1);
		var policies = await policyResolver.Value.ResolveAllAsync(payrollMonth);
		var employees = await scopedEmployeeResolver.Value.GetScopedPayrollEmployeesAsync(
			payrollMonth.Year, payrollMonth.Month, includeUnknownStageEmployees: false);
		if (employees.Count > ShikshaMitra.HR.Reports.HrReportingEngine.MaximumPopulation)
			throw new Volo.Abp.BusinessException(HRErrorCodes.ReportPopulationTooLarge);
		var employeeIds = employees.Select(x => x.Id).ToList();
		// An empty roster still needs the school's treatments and policy evidence for the preview fingerprint.
		IReadOnlyDictionary<Guid, PayrollCompensationRevisionResolution> compensation;
		if (employeeIds.Count == 0)
			compensation = new Dictionary<Guid, PayrollCompensationRevisionResolution>();
		else
		{
			var existingComponents = await payrollComponentRepository.Value.GetByEmployeeIdsAsync(employeeIds);
			var existingComponentsByEmployee = existingComponents.SelectMany(x => x).ToLookup(x => x.EmployeeId);
			compensation = await compensationRevisionResolver.Value.ResolveAsync(
				employeeIds, payrollMonth.Year, payrollMonth.Month, existingComponentsByEmployee);
		}
		var effectiveTreatments = await treatmentRepository.Value.GetListAsync(x =>
			x.SchemeCode == StatutorySchemeCodes.EmployeeStateInsurance &&
			x.EffectiveFrom <= payrollMonth &&
			(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= payrollMonth));
		var treatments = effectiveTreatments
			.OrderByDescending(x => x.EffectiveFrom)
			.GroupBy(x => x.ComponentId)
			.ToDictionary(x => x.Key, x => x.First().Treatment);
		foreach (var earning in await earningComponentRepository.Value.GetListAsync(x => x.IsActive))
			treatments.TryAdd(earning.Id, EsiWageDefaults.ByName.GetValueOrDefault(earning.Name, StatutoryWageTreatment.Unclassified));
		foreach (var treatment in savedConfiguration?.GetTreatments() ?? []) treatments[treatment.Key] = treatment.Value;
		foreach (var treatment in draft?.Treatments ?? [])
			treatments[treatment.ComponentId] = Enum.Parse<StatutoryWageTreatment>(treatment.Treatment);
		Dictionary<Guid, PayrollStatutoryProfile> profiles = compensation.Count == 0
			? [] : await profileResolver.Value.ResolveAsync(payrollMonth, employeeIds);
		Dictionary<Guid, EmployeeStatutoryEnrollment> enrollments = employeeIds.Count == 0
			? [] : await enrollmentResolver.Value.ResolveAsync(payrollMonth, employeeIds);
		List<StatutoryOverride> overrideRows = employeeIds.Count == 0 ? [] : await overrideRepository.Value.GetListAsync(x =>
			x.SchemeCode == StatutorySchemeCodes.EmployeeStateInsurance && employeeIds.Contains(x.EmployeeId) &&
			x.EffectiveFrom <= payrollMonth && x.EffectiveTo >= payrollMonth);
		var overrides = overrideRows.ToLookup(x => x.EmployeeId);
		var activeEarnings = await earningComponentRepository.Value.GetListAsync(x => x.IsActive);
		var calculationSettings = configuration!.GetCalculationSettings();
		calculationSettings = calculationSettings with
		{
			EligibilityComponentIsActive = calculationSettings.EligibilityComponentId == null ||
			activeEarnings.Any(x => x.Id == calculationSettings.EligibilityComponentId),
			CalculationComponentIsActive = calculationSettings.CalculationComponentId == null ||
			activeEarnings.Any(x => x.Id == calculationSettings.CalculationComponentId)
		};
		var compensationContexts = new Dictionary<Guid, ShikshaMitra.HR.Payroll.Services.PayrollEsiStatutoryContext>();
		foreach (var (employeeId, salary) in compensation)
		{
			if (salary.Revision.EsiManagementMode == EsiManagement.External) continue;
			var selected = salary.Revision.EsiPolicyId is { } selectedId ? policies.GetValueOrDefault(selectedId) : null;
			if (selected == null) continue;
			var source = salary.Components.FirstOrDefault(x => x.SemanticType == PayrollComponentSemanticType.EmployeeStateInsurance)
				?? new EmployeePayrollComponent(Guid.Empty, employeeId, "Employee State Insurance (ESI) - Auto", null, null, 0m,
					true, false, null, SalaryComponentType.Fixed, SalaryComponentDependency.None, false, false, PayrollComponentSemanticType.EmployeeStateInsurance);
			compensationContexts[employeeId] = new(payrollMonth, selected.Rule, establishment!, enrollments.GetValueOrDefault(employeeId),
				treatments, overrides[employeeId].ToList(), source) { CalculationSettings = selected.Rule.GetPolicySettings() ?? calculationSettings };
		}
		if (compensationContexts.Count > 0)
			await esiCompensation.Value.RecalculateAsync(compensation, compensationContexts, profiles, payrollMonth);
		var items = new List<EmployeeStatutoryImpactDto>();

		foreach (var employee in employees.OrderBy(x => x.EmployeeName).ThenBy(x => x.EmployeeCode))
		{
			var enrollment = enrollments.GetValueOrDefault(employee.Id);
			if (!compensation.TryGetValue(employee.Id, out var compensationResolution) || !compensationResolution.Components.Any(x => x.IsEarning))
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
			var assigned = compensationResolution.Revision.EsiPolicyId is { } assignedId ? policies.GetValueOrDefault(assignedId) : null;
			if (assigned == null) throw EsiPolicyResolver.NotEffective(compensationResolution.Revision.EsiPolicyId, payrollMonth);
			var employeeSettings = assigned.Rule.GetPolicySettings() ?? calculationSettings;
			employeeSettings = employeeSettings with {
				EligibilityComponentIsActive = employeeSettings.EligibilityComponentId == null || activeEarnings.Any(x => x.Id == employeeSettings.EligibilityComponentId),
				CalculationComponentIsActive = employeeSettings.CalculationComponentId == null || activeEarnings.Any(x => x.Id == employeeSettings.CalculationComponentId) };
			var wageLines = compensationResolution.Components
				.Where(x => x.IsEarning)
				.Select(x => new StatutoryWageLine(
					x.ComponentId ?? x.Id,
					x.Name,
					x.Amount,
					treatments.GetValueOrDefault(x.ComponentId ?? x.Id, StatutoryWageTreatment.Unclassified), x.IsTemp, x.SemanticType == PayrollComponentSemanticType.Basic))
				.ToList();
			var calculation = EsiStatutoryCalculator.Calculate(
				payrollMonth, assigned.Rule, establishment, enrollment, wageLines,
				overrides[employee.Id].ToList(), calculationSettings: employeeSettings, payrollProfile: profiles.GetValueOrDefault(employee.Id));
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

		var summary = BuildImpactSummary(items, establishment, activeEarnings, treatments, calculationSettings);
		var inputEvidence = BuildInputEvidence(calculationSettings, policies, employees, activeEarnings, compensation, enrollments, overrides);
		var previewFingerprint = BuildFingerprint(monthYear, establishment, effectiveTreatments, items, summary, inputEvidence);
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
