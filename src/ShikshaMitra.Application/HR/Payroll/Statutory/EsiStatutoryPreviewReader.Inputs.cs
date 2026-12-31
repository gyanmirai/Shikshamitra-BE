using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Templates;

namespace ShikshaMitra.HR.Payroll.Statutory;

public sealed partial class EsiStatutoryPreviewReader
{
	private async Task<PreviewInputs?> ReadInputsAsync(DateTime payrollMonth, EsiConfigurationDraftDto? draft, bool includeDetails)
	{
		var savedConfiguration = await configurationResolver.ResolveAsync(payrollMonth);
		var configuration = draft == null ? savedConfiguration
			: new EsiPayrollConfiguration(Guid.Empty, null, payrollMonth, draft.Enabled, draft.RegistrationNumber,
				draft.CoveredSince, "PREVIEW", calculationSettings: draft.CalculationSettings);
		var establishment = configuration?.ToCalculationEstablishment();
		if (establishment == null) return null;

		List<Employee> employees = includeDetails
			? await scopedEmployeeResolver.Value.GetScopedPayrollEmployeesAsync(
				payrollMonth.Year, payrollMonth.Month, includeUnknownStageEmployees: false) : [];
		var ids = includeDetails ? employees.Select(x => x.Id).ToArray()
			: (await scopedEmployeeResolver.Value.ReadScopedEligibleIdsAsync(payrollMonth.Year, payrollMonth.Month)).ToArray();
		if (ids.Length > ShikshaMitra.HR.Reports.HrReportingEngine.MaximumPopulation)
			throw new Volo.Abp.BusinessException(HRErrorCodes.ReportPopulationTooLarge);
		// An empty roster still needs the school's treatments and policy evidence for the preview fingerprint.
		IReadOnlyDictionary<Guid, PayrollCompensationRevisionResolution> compensation;
		if (ids.Length == 0)
			compensation = new Dictionary<Guid, PayrollCompensationRevisionResolution>();
		else
			compensation = await compensationRevisionResolver.Value.ResolveAsync(
				ids, payrollMonth.Year, payrollMonth.Month);
		var (treatments, effectiveTreatments) = await treatmentReader.Value.ReadWithEvidenceAsync(payrollMonth, savedConfiguration);
		var activeEarnings = await store.ActiveEarningsAsync();
		foreach (var treatment in draft?.Treatments ?? [])
			treatments[treatment.ComponentId] = Enum.Parse<StatutoryWageTreatment>(treatment.Treatment);
		// Only the detailed preview displays enrollment for missing or externally managed salaries.
		var employeeIds = includeDetails ? ids : compensation
			.Where(x => x.Value.Revision.EsiManagementMode != EsiManagement.External)
			.Select(x => x.Key).ToArray();
		IReadOnlyDictionary<Guid, EsiPolicyResolution> policies = includeDetails || employeeIds.Length > 0
			? await policyResolver.Value.ResolveAllAsync(payrollMonth) : new Dictionary<Guid, EsiPolicyResolution>();
		// The selected approved revisions already carry the legacy PF choice for this scope and month.
		Dictionary<Guid, EmployeeStatutoryEnrollment> registered = employeeIds.Length == 0
			? [] : (await store.EnrollmentsAsync(employeeIds)).ToDictionary(x => x.EmployeeId);
		Dictionary<Guid, PayrollStatutoryProfile> profiles = employeeIds.Length == 0
			? [] : await profileResolver.Value.ResolveAsync(payrollMonth, employeeIds,
				compensation.ToDictionary(x => x.Key, x => x.Value.Revision.PfRuleId.HasValue), registered);
		Dictionary<Guid, EmployeeStatutoryEnrollment> enrollments = employeeIds.Length == 0
			? [] : await enrollmentResolver.Value.ResolveAsync(payrollMonth, employeeIds, profiles, registered);
		List<StatutoryOverride> overrideRows = employeeIds.Length == 0 ? [] : await store.OverridesOnAsync(payrollMonth, employeeIds);
		var overrides = overrideRows.ToLookup(x => x.EmployeeId);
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
				?? PayrollEsiContextResolver.BuildTransientDeduction(employeeId, selected.Rule.Id);
			compensationContexts[employeeId] = new(payrollMonth, selected.Rule, establishment, enrollments.GetValueOrDefault(employeeId),
				treatments, overrides[employeeId].ToList(), source) { CalculationSettings = selected.Rule.GetPolicySettings() ?? calculationSettings };
		}
		if (compensationContexts.Count > 0)
			await esiCompensation.Value.RecalculateAsync(compensation, compensationContexts, profiles, payrollMonth);
		return new PreviewInputs(payrollMonth, establishment, employees, ids, compensation, treatments,
			effectiveTreatments, activeEarnings, policies, profiles, enrollments, overrides, calculationSettings);
	}

	private sealed record PreviewInputs(
		DateTime PayrollMonth, StatutoryEstablishment Establishment, List<Employee> Employees, Guid[] EmployeeIds,
		IReadOnlyDictionary<Guid, PayrollCompensationRevisionResolution> Compensation,
		Dictionary<Guid, StatutoryWageTreatment> Treatments, List<PayrollComponentStatutoryTreatment> EffectiveTreatments,
		List<EarningComponent> ActiveEarnings, IReadOnlyDictionary<Guid, EsiPolicyResolution> Policies,
		Dictionary<Guid, PayrollStatutoryProfile> Profiles, Dictionary<Guid, EmployeeStatutoryEnrollment> Enrollments,
		ILookup<Guid, StatutoryOverride> Overrides, EsiCalculationSettings CalculationSettings)
	{
		public PayrollCompensationRevisionResolution? SalaryFor(Guid employeeId) =>
			Compensation.TryGetValue(employeeId, out var salary) && salary.Components.Any(x => x.IsEarning) ? salary : null;

		public (EsiStatutoryCalculationResult Result, EsiCalculationSettings Settings) Calculate(
			Guid employeeId, PayrollCompensationRevisionResolution compensationResolution)
		{
			var enrollment = Enrollments.GetValueOrDefault(employeeId);
			var assigned = compensationResolution.Revision.EsiPolicyId is { } assignedId ? Policies.GetValueOrDefault(assignedId) : null;
			if (assigned == null) throw EsiPolicyResolver.NotEffective(compensationResolution.Revision.EsiPolicyId, PayrollMonth);
			var employeeSettings = assigned.Rule.GetPolicySettings() ?? CalculationSettings;
			employeeSettings = employeeSettings with {
				EligibilityComponentIsActive = employeeSettings.EligibilityComponentId == null || ActiveEarnings.Any(x => x.Id == employeeSettings.EligibilityComponentId),
				CalculationComponentIsActive = employeeSettings.CalculationComponentId == null || ActiveEarnings.Any(x => x.Id == employeeSettings.CalculationComponentId) };
			var wageLines = compensationResolution.Components
				.Where(x => x.IsEarning)
				.Select(x => new StatutoryWageLine(
					x.ComponentId ?? x.Id,
					x.Name,
					x.Amount,
					PayrollWageTreatment.Resolve(Treatments, x.ComponentId ?? x.Id, x.SemanticType), x.IsTemp, x.SemanticType == PayrollComponentSemanticType.Basic))
				.ToList();
			var calculation = EsiStatutoryCalculator.Calculate(
				PayrollMonth, assigned.Rule, Establishment, enrollment, wageLines,
				Overrides[employeeId].ToList(), calculationSettings: employeeSettings, payrollProfile: Profiles.GetValueOrDefault(employeeId));
			return (calculation, employeeSettings);
		}
	}
}
