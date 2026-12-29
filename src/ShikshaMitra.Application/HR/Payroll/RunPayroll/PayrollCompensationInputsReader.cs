using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Combines the effective compensation revision with the statutory configuration for the month.</summary>
public class PayrollCompensationInputsReader(
	IEmployeePayrollComponentRepository payrollComponentRepository,
	PayrollComponentVersionResolver componentVersionResolver,
	PayrollCompensationRevisionResolver compensationRevisionResolver,
	PfEligibilityResolver pfEligibilityResolver,
	EmployeeStatutoryProfileResolver statutoryProfiles,
	IProfessionalTaxRepository professionalTaxRepository,
	PayrollEsiContextResolver esiContextResolver,
	PayrollEsiPolicyCompensationRecalculator esiCompensation) : ITransientDependency
{
	internal async Task<PayrollCompensationInputs> ReadAsync(
		string internalMonthYear, int year, int month, List<Guid> employeeIds, PayrollCorrectionInputs? correction)
	{
		var payrollMonth = new DateTime(year, month, 1);
		var pfCoverage = await pfEligibilityResolver.GetCoverageAsync(payrollMonth);
		var pfHandledExternally = pfCoverage?.IsHandledExternally == true;
		var applicationProfiles = (await statutoryProfiles.ResolveAsync(payrollMonth, employeeIds)).ToDictionary(x => x.Key, x => x.Value);
		var componentsByEmployee = await payrollComponentRepository.GetByEmployeeIdsAsync(employeeIds);
		var resolvedComponentsByEmployee = await componentVersionResolver.ResolveByEmployeeAsync(
			componentsByEmployee,
			internalMonthYear);
		var compensationByEmployee = await compensationRevisionResolver.ResolveAsync(
			employeeIds,
			year,
			month,
			resolvedComponentsByEmployee);
		foreach (var (employeeId, resolution) in compensationByEmployee)
			if (resolution.Revision.EsiManagementMode == Statutory.EsiManagement.External && applicationProfiles.TryGetValue(employeeId, out var profile))
				applicationProfiles[employeeId] = profile with { ApplyEsic = false, EsicDisabledReason = resolution.Revision.EsiExternalReason };
		var professionalTaxSlabs = await professionalTaxRepository.GetByJurisdictionAsync(payrollMonth);
		var esi = await esiContextResolver.ResolvePayrollAsync(payrollMonth, employeeIds, compensationByEmployee, correction);
		await esiCompensation.RecalculateAsync(compensationByEmployee, esi.Contexts, applicationProfiles, payrollMonth, pfHandledExternally);
		return new PayrollCompensationInputs(pfCoverage, applicationProfiles, compensationByEmployee,
			professionalTaxSlabs, esi.ConfigurationId, esi.Contexts, esi.MissingPolicy, esi.Treatments);
	}
}

internal sealed record PayrollCompensationInputs(
	PfCoverageConfiguration? PfCoverage,
	IReadOnlyDictionary<Guid, PayrollStatutoryProfile> ApplicationProfiles,
	IReadOnlyDictionary<Guid, PayrollCompensationRevisionResolution> CompensationByEmployee,
	IReadOnlyDictionary<string, IReadOnlyList<ProfessionalTax>> ProfessionalTaxSlabs,
	Guid? EsiConfigurationId,
	IReadOnlyDictionary<Guid, PayrollEsiStatutoryContext> EsiContexts,
	IReadOnlySet<Guid> MissingEsiPolicy,
	IReadOnlyDictionary<Guid, StatutoryWageTreatment> WageTreatments)
{
	internal bool PfHandledExternally => PfCoverage?.IsHandledExternally == true;
}
