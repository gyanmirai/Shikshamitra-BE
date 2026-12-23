using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Users;
using H = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.HR.Setup;

/// <summary>Configuration-only checks. Never invoke calculation resolvers that initialize defaults.</summary>
public class HrSetupPayrollReadinessReader(
	IRepository<EarningComponent, Guid> earnings, IRepository<DeductionComponent, Guid> deductions,
	IRepository<SalaryStructureTemplate, Guid> templates, IRepository<SalaryStructureTemplateVersion, Guid> versions,
	IRepository<ProvidentFund, Guid> pf, IRepository<ProfessionalTax, Guid> professionalTax,
	IRepository<EsiPayrollConfiguration, Guid> esiConfigurations, EsiPolicyResolver esiPolicies,
	IRepository<PfCoverageConfiguration, Guid> pfCoverage, IUserScopeService scope, ICurrentUser currentUser,
	IPermissionChecker permissions) : ITransientDependency
{
	public async Task<List<HrSetupCheckDto>> ReadAsync(Guid tenantId, DateTime now)
	{
		var rows = await earnings.GetListAsync(x => x.TenantId == tenantId);
		var byId = rows.ToDictionary(x => x.Id);
		var active = rows.Where(x => x.IsActive).ToList();
		var valid = active.Where(x => EarningUsable(x, byId)).Select(x => x.Id).ToHashSet();
		var result = new List<HrSetupCheckDto>
		{
			new() { Code = "earnings", Step = "earnings", State = rows.Count == 0 ? "missing" : active.Count == 0 ? "inactive" : valid.Count != active.Count ? "invalid" : "ready",
				Reason = valid.Count > 0 && valid.Count == active.Count ? "Active earning components are usable." : "Create usable earning components and resolve invalid percentage dependencies.",
				CanConfigure = await permissions.IsGrantedAsync(H.PayrollManagement_SettingsEarningComponents.View) && await permissions.IsGrantedAsync(H.PayrollManagement_SettingsEarningComponents.Add) }
		};
		var templateRows = await templates.GetListAsync(x => x.TenantId == tenantId);
		var versionRows = await versions.GetListAsync(x => x.TenantId == tenantId && x.Status == SalaryTemplateStatus.Published);
		var deductionIds = (await deductions.GetListAsync(x => x.TenantId == tenantId && x.IsActive)).Select(x => x.Id).ToHashSet();
		var month = new DateTime(now.Year, now.Month, 1);
		var schoolNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(now, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"));
		var coverageMonth = new DateTime(schoolNow.Year, schoolNow.Month, 1);
		var currentCoverage = (await pfCoverage.GetListAsync(x => x.TenantId == tenantId && !x.IsCancelled && x.EffectiveMonth <= coverageMonth))
			.OrderByDescending(x => x.EffectiveMonth).FirstOrDefault();
		var coverageConfigured = currentCoverage != null;
		result.Add(new() { Code = "pf-coverage", Step = "salary", State = coverageConfigured ? "ready" : "missing",
			Reason = coverageConfigured ? "School PF coverage is recorded for the current month." : "Record whether the school is covered under PF, with an effective month and evidence reference.",
			CanConfigure = await permissions.IsGrantedAsync(H.PayrollManagement_SettingsPfRule.View) &&
				await permissions.IsGrantedAsync(H.PayrollManagement_SettingsPfRule.Add) && currentUser.Id.HasValue &&
				HrUserScopeAccess.HasHrWideAccess(await scope.GetUserScopeAsync(currentUser.Id.Value)) });
		var pfRules = await pf.GetListAsync(x => x.TenantId == tenantId && x.IsActive && x.EffectiveFrom <= coverageMonth &&
			(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= coverageMonth) && (x.EmployeePercentage > 0 || x.EmployerPercentage > 0));
		var coverageRequiresRule = currentCoverage?.IsCovered == true;
		var taxRules = await professionalTax.GetByJurisdictionAsync(coverageMonth, tenantId);
		var esiRules = await esiPolicies.ResolveAllAsync(month);
		var configurations = await esiConfigurations.GetListAsync(x => x.TenantId == tenantId && !x.IsCancelled && x.EffectiveMonth <= month);
		var available = new TemplateDependencies(valid, deductionIds, pfRules.Select(x => x.Id).ToHashSet(),
			taxRules.Keys.Any(PayrollJurisdiction.IsSupported),
			configurations.Count == 0 ? [] : esiRules.Where(x => !x.Value.Policy.IsArchived).Select(x => x.Key).ToHashSet());
		var (usable, dependencies) = AssessTemplates(templateRows, versionRows, available);
		result.Add(new() { Code = "salary-template", Step = "salary", State = TemplateState(templateRows, usable),
			Reason = usable ? "An active salary template and its required dependencies are usable." : "Create or repair an active salary template, preview it, and resolve its required dependencies.",
			CanConfigure = await permissions.IsGrantedAsync(H.PayrollManagement_SettingsSalaryTemplates.View) && (await permissions.IsGrantedAsync(H.PayrollManagement_SettingsSalaryTemplates.Add) || await permissions.IsGrantedAsync(H.PayrollManagement_SettingsSalaryTemplates.Edit)) });
		if (coverageRequiresRule)
		{
			var ruleReady = pfRules.Count > 0 && (usable || !dependencies.Contains("pf"));
			result.Add(new() { Code = "pf", Step = "salary", State = ruleReady ? "ready" : "missing",
				Reason = ruleReady ? "An effective PF rule is available." : "The school is covered under PF. Create an active contribution rule effective for the current payroll month and resolve template dependencies.",
				CanConfigure = await CanConfigureDependencyAsync("pf") });
		}
		if (!usable)
			foreach (var dependency in dependencies.Where(x => x != "earnings" && (x != "pf" || !coverageRequiresRule)).OrderBy(x => x))
				result.Add(new() { Code = dependency, Step = "salary", State = "missing", Reason = $"Resolve {dependency} configuration required by the salary template, then preview and save the template again.",
					CanConfigure = await CanConfigureDependencyAsync(dependency) });
		return result;
	}

	private static string TemplateState(IReadOnlyCollection<SalaryStructureTemplate> templates, bool usable)
	{
		if (usable) return "ready";
		if (templates.Count == 0) return "missing";
		return templates.All(x => x.Status == SalaryTemplateStatus.Archived) ? "inactive" : "invalid";
	}

	private sealed record TemplateDependencies(HashSet<Guid> Earnings, HashSet<Guid> Deductions, HashSet<Guid> PfRules,
		bool HasTaxSlabs, HashSet<Guid> EsiPolicies);

	private static (bool Usable, HashSet<string> Missing) AssessTemplates(
		IEnumerable<SalaryStructureTemplate> templateRows, IEnumerable<SalaryStructureTemplateVersion> versionRows,
		TemplateDependencies available)
	{
		var dependencies = new HashSet<string>();
		var published = versionRows.ToLookup(x => (x.TemplateId, x.VersionNumber));
		foreach (var template in templateRows.Where(x => x.Status == SalaryTemplateStatus.Published))
		{
			if (template.PublishedVersion is not { } number) continue;
			var version = published[(template.Id, number)].SingleOrDefault();
			if (version == null) continue;
			try
			{
				var rules = version.GetRules();
				SalaryTemplateCalculator.ValidateRules(rules);
				var missing = new HashSet<string>();
				if (rules.Any(x => x.LineKind == SalaryTemplateLineKind.Earning && !available.Earnings.Contains(x.ComponentId))) missing.Add("earnings");
				if (rules.Any(x => x.LineKind == SalaryTemplateLineKind.Deduction && !available.Deductions.Contains(x.ComponentId))) missing.Add("deductions");
				if ((version.DefaultPfApplicable || rules.Any(x => x.FormulaType == SalaryTemplateFormulaType.EmployeeProvidentFund)) &&
					(version.DefaultPfRuleId is not { } pfId || !available.PfRules.Contains(pfId))) missing.Add("pf");
				if (rules.Any(x => x.FormulaType == SalaryTemplateFormulaType.ProfessionalTax) && !available.HasTaxSlabs) missing.Add("professional-tax");
				if (version.DefaultEsiManagementMode == EsiManagement.InPlatform &&
					(version.DefaultEsiPolicyId is not { } esiId || !available.EsiPolicies.Contains(esiId))) missing.Add("esi");
				dependencies.UnionWith(missing);
				if (missing.Count == 0 && !SalaryTemplateAppService.RequiresSetup(version)) return (true, dependencies);
			}
			catch (BusinessException) { /* Persisted invalid rules require template repair. */ }
			catch (JsonException) { /* Persisted malformed rules must not be reported as usable. */ }
			catch (ArgumentException) { /* Persisted invalid fields require template repair. */ }
		}
		return (false, dependencies);
	}

	private async Task<bool> CanConfigureDependencyAsync(string dependency) => dependency switch
	{
		"deductions" => await permissions.IsGrantedAsync(H.PayrollManagement_SettingsDeductionComponents.View) &&
			await permissions.IsGrantedAsync(H.PayrollManagement_SettingsDeductionComponents.Add),
		"pf" => await permissions.IsGrantedAsync(H.PayrollManagement_SettingsPfRule.Add),
		"professional-tax" => await permissions.IsGrantedAsync(H.PayrollManagement_SettingsProfessionalTax.Add),
		"esi" => await permissions.IsGrantedAsync(H.PayrollManagement_SettingsStatutorySchemes.View) &&
			await permissions.IsGrantedAsync(H.PayrollManagement_SettingsStatutorySchemes.Edit) &&
			await permissions.IsGrantedAsync(H.PayrollManagement_SettingsStatutorySchemes.Activate) &&
			await permissions.IsGrantedAsync(H.PayrollManagement_SettingsStatutorySchemes.ConfigureCalculation),
		_ => false
	};

	private static bool EarningUsable(EarningComponent x, IReadOnlyDictionary<Guid, EarningComponent> rows)
	{
		try
		{
			_ = new EarningComponent(x.Id, x.TenantId, x.Name, x.Description, x.ComponentType, x.CalculationType, x.Amount,
				x.Percentage, x.SelectedEarningComponentId, x.DependOn, x.VisibleInPayslip, x.DisplayOrder);
			EarningComponentManager.ValidateDependency(x.Id, x.CalculationType, x.SelectedEarningComponentId, x.DependOn, rows);
			return true;
		}
		catch (BusinessException) { return false; }
		catch (ArgumentException) { return false; }
	}
}
