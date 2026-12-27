using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollEsiContextResolver(
	EsiPolicyResolver policyResolver,
	EsiPayrollConfigurationResolver configurationResolver,
	EsiEnrollmentResolver enrollmentResolver,
	PayrollWageTreatmentReader treatmentReader,
	IRepository<StatutoryOverride, Guid> overrideRepository,
	IEarningComponentRepository earningComponentRepository)
	: ITransientDependency
{
	internal const string CanonicalEsiComponentName = "Employee State Insurance (ESI) - Auto";

	internal async Task<PayrollEsiInputs> ResolvePayrollAsync(DateTime payrollMonth, IReadOnlyCollection<Guid> employees,
		IReadOnlyDictionary<Guid, PayrollCompensationRevisionResolution> compensation, PayrollCorrectionInputs? correction)
	{
		var configuration = await configurationResolver.ResolveAsync(payrollMonth);
		// Recovery also needs the component classifications when ESI contributions are disabled.
		var treatments = await treatmentReader.ReadAsync(payrollMonth, configuration);
		correction?.RestoreWageTreatments(treatments);
		var components = compensation.Values.SelectMany(x => x.Components).ToLookup(x => x.EmployeeId);
		var missing = new HashSet<Guid>();
		var contexts = await ResolveForConfigurationAsync(payrollMonth, employees, components, compensation,
			configuration, correction == null ? missing : null, treatments);
		return new PayrollEsiInputs(configuration?.Id, contexts, missing, treatments);
	}

	public async Task<IReadOnlyDictionary<Guid, PayrollEsiStatutoryContext>> ResolveAsync(
		int year,
		int month,
		IReadOnlyCollection<Guid> employeeIds,
		ILookup<Guid, EmployeePayrollComponent> componentsByEmployee,
		IReadOnlyDictionary<Guid, PayrollCompensationRevisionResolution>? compensation = null)
	{
		var payrollMonth = new DateTime(year, month, 1);
		return await ResolveForConfigurationAsync(
			payrollMonth, employeeIds, componentsByEmployee, compensation,
			await configurationResolver.ResolveAsync(payrollMonth));
	}

	internal async Task<IReadOnlyDictionary<Guid, PayrollEsiStatutoryContext>> ResolveForConfigurationAsync(
		DateTime payrollMonth,
		IReadOnlyCollection<Guid> employeeIds,
		ILookup<Guid, EmployeePayrollComponent> componentsByEmployee,
		IReadOnlyDictionary<Guid, PayrollCompensationRevisionResolution>? compensation,
		EsiPayrollConfiguration? configuration,
		ISet<Guid>? missingPolicyEmployees = null,
		IReadOnlyDictionary<Guid, StatutoryWageTreatment>? treatments = null)
	{
		var monthEnd = payrollMonth.AddMonths(1).AddDays(-1);
		var establishment = configuration?.ToCalculationEstablishment();
		if (establishment is null)
		{
			return new Dictionary<Guid, PayrollEsiStatutoryContext>();
		}

		var effectivePolicies = await policyResolver.ResolveAllAsync(payrollMonth);

		treatments ??= await treatmentReader.ReadAsync(payrollMonth, configuration);
		var requestedEmployeeIds = employeeIds.Distinct().ToHashSet();
		var activeEarnings = await earningComponentRepository.GetListAsync(x => x.IsActive);
		var enrollments = await enrollmentResolver.ResolveAsync(payrollMonth, requestedEmployeeIds);
		var overrides = (await overrideRepository.GetListAsync(x =>
			x.SchemeCode == StatutorySchemeCodes.EmployeeStateInsurance &&
			requestedEmployeeIds.Contains(x.EmployeeId) &&
			x.EffectiveFrom <= monthEnd &&
			x.EffectiveTo >= payrollMonth))
			.GroupBy(x => x.EmployeeId)
			.ToDictionary(x => x.Key, x => (IReadOnlyList<StatutoryOverride>) x.ToList());
		var configurationSettings = configuration!.GetCalculationSettings();
		configurationSettings = configurationSettings with
		{
			EligibilityComponentIsActive = configurationSettings.EligibilityComponentId == null ||
			activeEarnings.Any(x => x.Id == configurationSettings.EligibilityComponentId),
			CalculationComponentIsActive = configurationSettings.CalculationComponentId == null ||
			activeEarnings.Any(x => x.Id == configurationSettings.CalculationComponentId)
		};

		var result = new Dictionary<Guid, PayrollEsiStatutoryContext>();
		foreach (var employeeId in requestedEmployeeIds)
		{
			var revision = compensation?.GetValueOrDefault(employeeId)?.Revision;
			if (compensation != null && revision == null) continue;
			if (revision?.EsiManagementMode == EsiManagement.External) continue;
			var policy = revision?.EsiPolicyId is { } policyId ? effectivePolicies.GetValueOrDefault(policyId)
				: revision?.EsiManagementMode == EsiManagement.InPlatform ? null
				: effectivePolicies.Values.SingleOrDefault(x => x.Policy.IsDefault);
			if (policy == null)
			{
				// Only a preview can represent a failed row. Direct calculations must stop.
				if (missingPolicyEmployees == null) throw EsiPolicyResolver.NotEffective(revision?.EsiPolicyId, payrollMonth);
				missingPolicyEmployees.Add(employeeId);
				continue;
			}
			var rule = policy.Rule;
			var calculationSettings = rule.GetPolicySettings() ?? configurationSettings;
			calculationSettings = calculationSettings with {
				EligibilityComponentIsActive = calculationSettings.EligibilityComponentId == null || activeEarnings.Any(x => x.Id == calculationSettings.EligibilityComponentId),
				CalculationComponentIsActive = calculationSettings.CalculationComponentId == null || activeEarnings.Any(x => x.Id == calculationSettings.CalculationComponentId) };
			var source = componentsByEmployee[employeeId]
				.FirstOrDefault(x => !x.IsEarning && x.SemanticType == PayrollComponentSemanticType.EmployeeStateInsurance)
				?? BuildTransientDeduction(employeeId, rule.Id);
			result[employeeId] = new PayrollEsiStatutoryContext(
				payrollMonth,
				rule,
				establishment,
				enrollments.GetValueOrDefault(employeeId),
				treatments,
				overrides.GetValueOrDefault(employeeId) ?? [],
				source)
			{ CalculationSettings = calculationSettings };
		}

		return result;
	}

	internal static EmployeePayrollComponent BuildTransientDeduction(Guid employeeId, Guid ruleId) =>
		new(
			ruleId,
			employeeId,
			CanonicalEsiComponentName,
			null,
			"System-calculated staff ESI contribution",
			0m,
			isFixed: true,
			isTemp: false,
			applicableMonth: null,
			SalaryComponentType.Fixed,
			SalaryComponentDependency.None,
			isEarning: false,
			usesMasterValue: false,
			PayrollComponentSemanticType.EmployeeStateInsurance,
			statutoryRuleId: ruleId);
}

internal sealed record PayrollEsiInputs(Guid? ConfigurationId,
	IReadOnlyDictionary<Guid, PayrollEsiStatutoryContext> Contexts, IReadOnlySet<Guid> MissingPolicy,
	IReadOnlyDictionary<Guid, StatutoryWageTreatment> Treatments);
