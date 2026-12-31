using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.Templates;

internal sealed record SalaryTemplateEsiResolution(
	SalaryTemplateEsiEvaluationContext? Context,
	IReadOnlyList<string> Warnings,
	bool RegistrationPending,
	Guid? ConfigurationId, bool IsEnabled = false, Guid? PolicyId = null, string? PolicyName = null);

public class SalaryTemplateEsiContextResolver(
	EsiPolicyResolver policyResolver,
	EsiPayrollConfigurationResolver configurationResolver,
	EsiEnrollmentResolver enrollmentResolver,
	PayrollWageTreatmentReader treatmentReader,
	IRepository<StatutoryOverride, Guid> overrideRepository,
	IEarningComponentRepository earningComponentRepository,
	EmployeeStatutoryProfileResolver profileResolver)
	: ITransientDependency
{
	private const string SchemeCode = StatutorySchemeCodes.EmployeeStateInsurance;

	internal async Task<SalaryTemplateEsiResolution> ResolveAsync(
		DateTime effectiveMonth,
		Guid? employeeId, Guid? policyId = null, bool allowArchived = true, bool? legacyApplyPf = null)
	{
		var monthStart = new DateTime(effectiveMonth.Year, effectiveMonth.Month, 1);
		var monthEnd = monthStart.AddMonths(1).AddDays(-1);
		var configuration = await configurationResolver.ResolveAsync(monthStart);
		var establishment = configuration?.ToCalculationEstablishment();
		if (establishment == null)
		{
			return new SalaryTemplateEsiResolution(null, [], false, configuration?.Id);
		}

		var policy = await policyResolver.ResolveAsync(policyId, monthStart, allowArchived);
		var rule = policy.Rule;

		var treatments = await treatmentReader.ReadAsync(monthStart, configuration);
		EmployeeStatutoryEnrollment? enrollment = null;
		PayrollStatutoryProfile? profile = null;
		var activeEarnings = await earningComponentRepository.GetListAsync(x => x.IsActive);
		IReadOnlyList<StatutoryOverride> overrides = [];
		if (employeeId.HasValue)
		{
			var id = employeeId.Value;
			profile = legacyApplyPf.HasValue
				? await profileResolver.ResolveForPreviewAsync(id, monthStart, legacyApplyPf.Value)
				: await profileResolver.ResolveAsync(id, monthStart);
			var profiles = new Dictionary<Guid, PayrollStatutoryProfile> { [id] = profile };
			enrollment = (await enrollmentResolver.ResolveAsync(monthStart, [id], profiles)).GetValueOrDefault(id);
			overrides = await overrideRepository.GetListAsync(x =>
				x.SchemeCode == SchemeCode &&
				x.EmployeeId == employeeId.Value &&
				x.EffectiveFrom <= monthEnd &&
				x.EffectiveTo >= monthStart);
		}

		var calculationSettings = rule.GetPolicySettings() ?? configuration!.GetCalculationSettings();
		calculationSettings = calculationSettings with
		{
			EligibilityComponentIsActive = calculationSettings.EligibilityComponentId == null ||
			activeEarnings.Any(x => x.Id == calculationSettings.EligibilityComponentId),
			CalculationComponentIsActive = calculationSettings.CalculationComponentId == null ||
			activeEarnings.Any(x => x.Id == calculationSettings.CalculationComponentId)
		};
		var context = new SalaryTemplateEsiEvaluationContext(
			monthStart,
			rule,
			establishment,
			enrollment,
			treatments,
			overrides,
			rule.Id,
			RunPayroll.PayrollEsiContextResolver.CanonicalEsiComponentName)
		{ CalculationSettings = calculationSettings, PayrollProfile = profile };
		return new SalaryTemplateEsiResolution(
			context,
			enrollment?.Status == EmployeeStatutoryEnrollmentStatus.RegistrationPending
				? ["ESI_REGISTRATION_PENDING"]
				: [],
			enrollment?.Status == EmployeeStatutoryEnrollmentStatus.RegistrationPending, configuration?.Id, true, policy.Policy.Id, policy.Policy.Name);
	}
}
