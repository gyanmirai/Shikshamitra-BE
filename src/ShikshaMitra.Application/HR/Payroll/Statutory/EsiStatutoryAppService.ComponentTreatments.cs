using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using EsiPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsStatutorySchemes;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.Statutory;

public partial class EsiStatutoryAppService
{
	[Authorize(EsiPermissions.View)]
	public async Task<List<PayrollComponentStatutoryTreatmentDto>> GetComponentTreatmentsAsync(DateTime? effectiveOn = null)
	{
		await AuthorizationService.CheckAsync(EsiPermissions.View);
		return await ReadComponentTreatmentsAsync((effectiveOn ?? Clock.Now).Date);
	}

	internal async Task<List<PayrollComponentStatutoryTreatmentDto>> ReadComponentTreatmentsAsync(DateTime effectiveDate)
	{
		var componentCatalog = await GetWageComponentCatalogAsync(effectiveDate);
		var componentIds = componentCatalog.Select(x => x.Id).ToList();
		var treatments = await treatmentRepository.Value.GetListAsync(x =>
			x.SchemeCode == StatutorySchemeCodes.EmployeeStateInsurance &&
			componentIds.Contains(x.ComponentId) &&
			x.EffectiveFrom <= effectiveDate &&
			(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= effectiveDate));
		var byComponent = treatments
			.OrderByDescending(x => x.EffectiveFrom)
			.GroupBy(x => x.ComponentId)
			.ToDictionary(x => x.Key, x => x.First());

		var configured = (await configurationResolver.Value.ResolveAsync(effectiveDate))?.GetTreatments();
		return componentCatalog.Select(component =>
		{
			var treatment = byComponent.GetValueOrDefault(component.Id);
			return new PayrollComponentStatutoryTreatmentDto
			{
				ComponentId = component.Id,
				ComponentName = component.Name,
				Treatment = (configured != null && configured.TryGetValue(component.Id, out var configuredTreatment)
					? configuredTreatment : treatment?.Treatment ?? EsiWageDefaults.ByName.GetValueOrDefault(component.Name, StatutoryWageTreatment.Unclassified)).ToString(),
				EffectiveFrom = treatment?.EffectiveFrom ?? effectiveDate,
				EffectiveTo = treatment?.EffectiveTo
			};
		}).ToList();
	}

	private async Task<List<WageComponentCatalogItem>> GetWageComponentCatalogAsync(DateTime effectiveDate)
	{
		var catalog = (await earningComponentRepository.Value.GetListAsync(x => x.IsActive))
			.OrderBy(x => x.DisplayOrder)
			.ThenBy(x => x.Name)
			.Select(x => new WageComponentCatalogItem(x.Id, x.Name))
			.ToList();
		var employees = await scopedEmployeeResolver.Value.GetScopedPayrollEmployeesAsync(
			effectiveDate.Year, effectiveDate.Month, includeUnknownStageEmployees: true);
		var employeeIds = employees.Select(x => x.Id).ToList();
		var employeeNames = employees.ToDictionary(x => x.Id, x => x.EmployeeName);
		var components = await componentVersionResolver.Value.ResolveByEmployeeAsync(
			await payrollComponentRepository.Value.GetByEmployeeIdsAsync(employeeIds),
			effectiveDate.ToString("yyyy-MM", CultureInfo.InvariantCulture));
		var customComponents = employeeIds
			.SelectMany(employeeId => PayrollComponentMonthScope.FilterForMonth(
				components[employeeId], effectiveDate.Year, effectiveDate.Month))
			.Where(x => x.IsEarning && !x.ComponentId.HasValue)
			.Select(x => new WageComponentCatalogItem(
				x.Id,
				$"{x.Name} - {employeeNames.GetValueOrDefault(x.EmployeeId, "Employee-specific")}"));
		catalog.AddRange(customComponents);
		var month = effectiveDate.ToString("yyyy-MM", CultureInfo.InvariantCulture);
		var adjustments = await adjustmentRepository.Value.GetListAsync(x =>
			x.IsEarning && x.MonthYear == month && employeeIds.Contains(x.EmployeeId));
		catalog.AddRange(adjustments.Select(x => new WageComponentCatalogItem(
			x.Id, $"{x.Name} - {employeeNames.GetValueOrDefault(x.EmployeeId, "Employee-specific")}")));
		return catalog.GroupBy(x => x.Id).Select(x => x.First()).ToList();
	}

	private sealed record WageComponentCatalogItem(Guid Id, string Name);
}
