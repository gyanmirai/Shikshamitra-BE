using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Employees;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.Templates;

public partial class SalaryTemplateAppService
{
	public async Task<SalaryTemplateListDto> GetListAsync()
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsSalaryTemplates.View);
		return await ReadListAsync(activeOnly: false);
	}

	public async Task<SalaryTemplateListDto> GetActiveListAsync()
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_CompensationRevisions.Manage);
		return await ReadListAsync(activeOnly: true);
	}

	private async Task<SalaryTemplateListDto> ReadListAsync(bool activeOnly)
	{
		using var templateTracking = templateRepository.DisableTracking();
		using var versionTracking = versionRepository.DisableTracking();
		var templates = await templateRepository.GetQueryableAsync();
		var versions = await versionRepository.GetQueryableAsync();
		if (activeOnly)
			templates = templates.Where(x => x.Status == SalaryTemplateStatus.Published && x.PublishedVersion.HasValue);

		// Count history in SQL and select the editable version in the same statement.
		var rows = await asyncExecuter.ToListAsync(
			from template in templates
			join published in versions.Where(x => x.Status == SalaryTemplateStatus.Published)
				on new { TemplateId = template.Id, Number = template.PublishedVersion }
				equals new { published.TemplateId, Number = (int?)published.VersionNumber } into publishedVersions
			from published in publishedVersions.DefaultIfEmpty()
			join latest in versions
				on new { TemplateId = template.Id, Number = published == null ? (int?)template.LatestVersion : null }
				equals new { latest.TemplateId, Number = (int?)latest.VersionNumber } into latestVersions
			from latest in latestVersions.DefaultIfEmpty()
			orderby template.IsDefault descending, template.Name
			select new
			{
				Template = template,
				Published = published,
				Latest = latest,
				VersionCount = versions.Count(x => x.TemplateId == template.Id)
			});
		return new SalaryTemplateListDto
		{
			Items = rows
				.Select(row => Map(row.Template, row.Published, row.Published ?? row.Latest, row.VersionCount))
				.Where(x => !activeOnly || x.Status == "ACTIVE")
				.ToList()
		};
	}

	public async Task<SalaryTemplateComponentCatalogDto> GetComponentCatalogAsync()
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsSalaryTemplates.View);
		var earnings = await asyncExecuter.ToListAsync(
			(await earningComponentRepository.GetQueryableAsync()).Where(x => x.IsActive).OrderBy(x => x.DisplayOrder).ThenBy(x => x.Name));
		var deductions = await asyncExecuter.ToListAsync(
			(await deductionComponentRepository.GetQueryableAsync())
				.Where(x => x.IsActive && x.Name != CanonicalEsiComponentName)
				.OrderBy(x => x.DisplayOrder)
				.ThenBy(x => x.Name));

		return new SalaryTemplateComponentCatalogDto
		{
			Items = earnings.Select(x => new SalaryTemplateComponentCatalogItemDto
				{
					ComponentId = x.Id,
					Name = x.Name,
					Description = x.Description,
					LineKind = "EARNING",
					CalculationType = x.CalculationType.ToString().ToUpperInvariant(),
					CalculationBase = x.DependOn == ComponentDependency.Gross ? "GROSS" : "COMPONENT",
					DefaultValue = x.CalculationType == CalculationType.Percentage ? x.Percentage : x.Amount,
					BasisComponentId = x.SelectedEarningComponentId
				})
				.Concat(deductions.Select(x => new SalaryTemplateComponentCatalogItemDto
				{
					ComponentId = x.Id,
					Name = x.Name,
					Description = x.Description,
					LineKind = "DEDUCTION",
					CalculationType = x.CalculationType.ToString().ToUpperInvariant(),
					CalculationBase = x.DependOn == ComponentDependency.Gross ? "GROSS" : "COMPONENT",
					DefaultValue = x.CalculationType == CalculationType.Percentage ? x.Percentage : x.Amount,
					BasisComponentId = x.SelectedDeductionComponentId
				}))
				.ToList()
		};
	}

	public async Task<SalaryTemplateDto> GetAsync(Guid id)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsSalaryTemplates.View);
		return await ReadAsync(id);
	}

	private async Task<SalaryTemplateDto> ReadAsync(Guid id)
	{
		var template = await templateRepository.GetAsync(id);
		return Map(template, await LoadVersionsAsync(id));
	}

	public async Task<SalaryTemplateVersionListDto> GetVersionsAsync(Guid id)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsSalaryTemplates.View);
		var template = await templateRepository.GetAsync(id);
		var versions = await LoadVersionsAsync(id);
		return new SalaryTemplateVersionListDto
		{
			Items = versions.OrderByDescending(x => x.VersionNumber).Select(x => MapVersion(x, template.PublishedVersion)).ToList()
		};
	}

	private async Task<IReadOnlyList<SalaryStructureTemplateVersion>> LoadVersionsAsync(Guid templateId) =>
		await asyncExecuter.ToListAsync((await versionRepository.GetQueryableAsync()).Where(x => x.TemplateId == templateId));

	private static SalaryStructureTemplateVersion? FindActive(
		SalaryStructureTemplate template,
		IReadOnlyList<SalaryStructureTemplateVersion> versions) =>
		template.PublishedVersion.HasValue
			? versions.SingleOrDefault(x => x.VersionNumber == template.PublishedVersion.Value && x.Status == SalaryTemplateStatus.Published)
			: null;
}
