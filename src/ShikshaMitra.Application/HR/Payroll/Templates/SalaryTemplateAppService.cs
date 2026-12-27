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

[RemoteService(false)]
public partial class SalaryTemplateAppService(
	IRepository<SalaryStructureTemplate, Guid> templateRepository,
	IRepository<SalaryStructureTemplateVersion, Guid> versionRepository,
	Lazy<IEarningComponentRepository> earningComponentRepository,
	Lazy<IDeductionComponentRepository> deductionComponentRepository,
	Lazy<SalaryTemplateCalculationService> calculationService,
	Lazy<SalaryTemplatePreviewProofService> previewProofService,
	IAsyncQueryableExecuter asyncExecuter,
	IClock clock, Lazy<IEmployeeAuthorizationService> employeeAuthorizationService,
	IPayrollInputRevisionStore fence) : ApplicationService, ISalaryTemplateAppService
{
	private const string CanonicalEsiComponentName = "Employee State Insurance (ESI) - Auto";
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsSalaryTemplates.Add)]
	[UnitOfWork(isTransactional: true)]
	public virtual async Task<SalaryTemplateDto> CreateAsync(SaveSalaryTemplateDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsSalaryTemplates.Add);
		await fence.LockAsync();
		var replay = await FindIdempotentSaveAsync(input.IdempotencyKey);
		if (replay != null)
		{
			EnsureEsiAssignmentMatchesReplay(replay, input);
			previewProofService.Value.Validate(input.PreviewToken, PreviewBinding(ToPreview(input)), replay: true);
			return await ReadAsync(replay.TemplateId);
		}

		await EnsureNameAvailableAsync(input.Name);
		var rules = MapRules(input.Rules);
		await ValidateSaveAsync(input);

		var template = new SalaryStructureTemplate(GuidGenerator.Create(), CurrentTenant.Id, input.Name, input.Description);
		var version = NewVersion(template, 1, rules, input);
		version.Publish(clock.Now);
		template.MarkPublished(1);
		var hasDefault = await asyncExecuter.AnyAsync((await templateRepository.GetQueryableAsync()).Where(x => x.IsDefault));
		if (!hasDefault)
		{
			template.SetDefault(true);
		}

		await templateRepository.InsertAsync(template, autoSave: false);
		await versionRepository.InsertAsync(version, autoSave: false);
		await UnitOfWorkManager.Current!.SaveChangesAsync();
		return Map(template, [version]);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsSalaryTemplates.Edit)]
	[UnitOfWork(isTransactional: true)]
	public virtual async Task<SalaryTemplateDto> UpdateAsync(Guid id, SaveSalaryTemplateDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsSalaryTemplates.Edit);
		await fence.LockAsync();
		var template = await templateRepository.GetAsync(id);
		EnsureNotArchived(template);
		var replay = await FindIdempotentSaveAsync(input.IdempotencyKey, id);
		if (replay != null)
		{
			EnsureEsiAssignmentMatchesReplay(replay, input);
			previewProofService.Value.Validate(input.PreviewToken, PreviewBinding(ToPreview(input, id)), replay: true);
			return await ReadAsync(id);
		}

		var versions = await LoadVersionsAsync(id);
		var active = FindActive(template, versions);
		if (input.ExpectedActiveVersionId != active?.Id ||
			string.IsNullOrWhiteSpace(input.ConcurrencyStamp) ||
			input.ConcurrencyStamp != template.ConcurrencyStamp)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateSaveConflict")
				.WithData("currentActiveVersionId", active?.Id.ToString() ?? "none")
				.WithData("currentActiveVersion", active?.VersionNumber.ToString() ?? "none")
				.WithData("currentConcurrencyStamp", template.ConcurrencyStamp);
		}

		await EnsureNameAvailableAsync(input.Name, template.Id);
		var rules = MapRules(input.Rules);
		await ValidateSaveAsync(input, id);
		template.SetDetails(input.Name, input.Description);

		SalaryStructureTemplateVersion version;
		if (active == null)
		{
			version = versions.Single(x => x.VersionNumber == template.LatestVersion);
			version.SetRules(rules);
			version.SetQuoteDefaults(ParseSalaryBasis(input.DefaultSalaryBasis), ParseProtectionPolicy(input.DefaultProtectionPolicy));
			version.SetPfDefaults(input.DefaultPfApplicable, input.DefaultPfRuleId);
			version.SetEsiAssignment(input.DefaultEsiManagementMode, input.DefaultEsiPolicyId, input.DefaultEsiExternalReason);
			version.SetSaveOperationKey(input.IdempotencyKey);
			version.Publish(clock.Now);
		}
		else
		{
			version = NewVersion(template, template.ReserveNextVersion(), rules, input);
			version.Publish(clock.Now);
			await versionRepository.InsertAsync(version, autoSave: false);
		}

		template.MarkPublished(version.VersionNumber);
		await templateRepository.UpdateAsync(template, autoSave: false);
		await versionRepository.UpdateAsync(version, autoSave: false);
		await UnitOfWorkManager.Current!.SaveChangesAsync();
		return await ReadAsync(id);
	}

	private SalaryStructureTemplateVersion NewVersion(
		SalaryStructureTemplate template,
		int versionNumber,
		IReadOnlyList<SalaryTemplateRule> rules,
		SaveSalaryTemplateDto input)
	{
		var version = new SalaryStructureTemplateVersion(
			GuidGenerator.Create(), CurrentTenant.Id, template.Id, versionNumber, rules,
			ParseSalaryBasis(input.DefaultSalaryBasis), ParseProtectionPolicy(input.DefaultProtectionPolicy),
			input.DefaultPfApplicable, input.DefaultPfRuleId, input.IdempotencyKey);
		version.SetEsiAssignment(input.DefaultEsiManagementMode, input.DefaultEsiPolicyId, input.DefaultEsiExternalReason);
		return version;
	}

	private async Task ValidateSaveAsync(SaveSalaryTemplateDto input, Guid? templateId = null)
	{
		var preview = ToPreview(input, templateId);
		ValidatePreviewInput(preview);
		SalaryTemplateCalculator.ValidateRules(MapRules(preview.Rules));
		previewProofService.Value.Validate(input.PreviewToken, PreviewBinding(preview));
		var result = await CalculatePreviewAsync(preview);
		EnsureSampleCanActivate(result);
		previewProofService.Value.Validate(input.PreviewToken, PreviewBinding(preview), result);
	}

	private static void EnsureSampleCanActivate(SalaryTemplateCalculationDto result)
	{
		if (result.EmployeeStateInsurance.IsConfigured && !result.EmployeeStateInsurance.CanCalculate)
			throw new BusinessException("HR:Payroll:SalaryTemplateSampleBlocked")
				.WithData("issues", result.EmployeeStateInsurance.IssueCodes)
				.WithData("unclassifiedEarnings", result.EmployeeStateInsurance.UnclassifiedEarnings
					.Select(x => new { componentId = x.ComponentId, name = x.Name }).ToArray())
				.WithData("effectiveMonth", result.EffectiveMonth.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture))
				.WithData("message", result.EmployeeStateInsurance.IssueCodes.Contains(EsiStatutoryCalculator.WageClassificationIssue)
					? "ESIC treatment is missing for the preview month. Review earning classifications, then preview again."
					: "ESIC setup blocks this salary preview. Review statutory settings, then preview again.");
	}

	private static void EnsureEsiAssignmentMatchesReplay(SalaryStructureTemplateVersion replay, SaveSalaryTemplateDto input)
	{
		if (replay.DefaultEsiManagementMode != input.DefaultEsiManagementMode || replay.DefaultEsiPolicyId != input.DefaultEsiPolicyId ||
			replay.DefaultEsiExternalReason != input.DefaultEsiExternalReason?.Trim())
			throw new BusinessException("HR:Payroll:SalaryTemplateSaveConflict");
	}

	private async Task EnsureNameAvailableAsync(string name, Guid? excludedId = null)
	{
		var normalized = name.Trim().ToLower();
		if (await asyncExecuter.AnyAsync((await templateRepository.GetQueryableAsync()).Where(x =>
			x.Id != excludedId && x.Name.ToLower() == normalized)))
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateNameExists").WithData("name", name);
		}
	}

	private async Task<SalaryStructureTemplateVersion?> FindIdempotentSaveAsync(string key, Guid? templateId = null) =>
		await asyncExecuter.FirstOrDefaultAsync((await versionRepository.GetQueryableAsync()).Where(x =>
			x.SaveOperationKey == key && (!templateId.HasValue || x.TemplateId == templateId.Value)));

	private static void EnsureNotArchived(SalaryStructureTemplate template)
	{
		if (template.Status == SalaryTemplateStatus.Archived)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateArchived");
		}
	}
}
