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
	public async Task ArchiveAsync(Guid id, ArchiveSalaryTemplateDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsSalaryTemplates.Archive);
		var template = await templateRepository.Value.GetAsync(id);
		if (template.IsDefault)
		{
			if (!input.ReplacementDefaultTemplateId.HasValue || input.ReplacementDefaultTemplateId.Value == id)
			{
				throw new BusinessException("HR:Payroll:SalaryTemplateReplacementDefaultRequired");
			}

			var replacement = await templateRepository.Value.GetAsync(input.ReplacementDefaultTemplateId.Value);
			var replacementVersions = await LoadVersionsAsync(replacement.Id);
			if (replacement.Status != SalaryTemplateStatus.Published ||
				!replacement.PublishedVersion.HasValue ||
				RequiresSetup(FindActive(replacement, replacementVersions)))
			{
				throw new BusinessException("HR:Payroll:SalaryTemplateReplacementDefaultInvalid");
			}

			template.SetDefault(false);
			await templateRepository.Value.UpdateAsync(template, autoSave: true);
			replacement.SetDefault(true);
			await templateRepository.Value.UpdateAsync(replacement, autoSave: false);
		}

		template.Archive();
		await templateRepository.Value.UpdateAsync(template, autoSave: true);
	}

	public async Task<SalaryTemplateDto> SetDefaultAsync(Guid id)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsSalaryTemplates.SetDefault);
		var template = await templateRepository.Value.GetAsync(id);
		var versions = await LoadVersionsAsync(id);
		if (template.Status != SalaryTemplateStatus.Published ||
			!template.PublishedVersion.HasValue ||
			RequiresSetup(FindActive(template, versions)))
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateMustBeActive");
		}

		var existingDefaults = await asyncExecuter.ToListAsync(
			(await templateRepository.Value.GetQueryableAsync()).Where(x => x.IsDefault && x.Id != id));
		foreach (var currentDefault in existingDefaults)
		{
			currentDefault.SetDefault(false);
			await templateRepository.Value.UpdateAsync(currentDefault, autoSave: false);
		}
		await UnitOfWorkManager.Current!.SaveChangesAsync();
		template.SetDefault(true);
		await templateRepository.Value.UpdateAsync(template, autoSave: true);
		return await ReadAsync(id);
	}
}
