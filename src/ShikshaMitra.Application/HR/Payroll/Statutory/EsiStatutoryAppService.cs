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

[RemoteService(false)]
public partial class EsiStatutoryAppService(
	HrSchoolClock schoolClock,
	Lazy<PayrollSelfActionGuard> selfActions,
	Lazy<IRepository<StatutoryEstablishment, Guid>> establishmentRepository,
	Lazy<IRepository<EmployeeStatutoryEnrollment, Guid>> enrollmentRepository,
	Lazy<IRepository<PayrollComponentStatutoryTreatment, Guid>> treatmentRepository,
	Lazy<IRepository<StatutoryOverride, Guid>> overrideRepository,
	Lazy<IEmployeeRepository> employeeRepository,
	Lazy<IEmployeeAuthorizationService> employeeAuthorizationService,
	Lazy<IEmployeePayrollComponentRepository> payrollComponentRepository,
	Lazy<IRepository<PayrollAdjustment, Guid>> adjustmentRepository,
	Lazy<PayrollComponentVersionResolver> componentVersionResolver,
	Lazy<PayrollScopedEmployeeResolver> scopedEmployeeResolver,
	Lazy<IUserScopeService> userScopeService,
	Lazy<IEarningComponentRepository> earningComponentRepository,
	Lazy<EsiStatutoryPreviewReader> previewReader,
	Lazy<EsiPayrollConfigurationResolver> configurationResolver,
	Lazy<EmployeeStatutoryProfileResolver> profileResolver,
	Lazy<EsiPolicyResolver> policyResolver)
	: ApplicationService, IEsiStatutoryAppService
{
	[Authorize(EsiPermissions.View)]
	public async Task<StatutoryRuleVersionDto> GetCurrentRuleAsync(DateTime? effectiveOn = null)
	{
		await AuthorizationService.CheckAsync(EsiPermissions.View);
		var rule = await ResolveRuleAsync(effectiveOn ?? (await schoolClock.ReadAsync()).LocalDate);
		return MapRule(rule);
	}

	[Authorize(EsiPermissions.View)]
	public async Task<StatutoryEstablishmentDto> GetEstablishmentAsync()
	{
		await AuthorizationService.CheckAsync(EsiPermissions.View);
		var establishment = await FindEstablishmentAsync();
		return establishment is null
			? new StatutoryEstablishmentDto()
			: MapEstablishment(establishment);
	}

	[Authorize(EsiPermissions.View)]
	public async Task<EsiAttentionDto> GetAttentionAsync(string monthYear)
	{
		await AuthorizationService.CheckAsync(EsiPermissions.View);
		if (!DateTime.TryParseExact(monthYear, "MM-yyyy", CultureInfo.InvariantCulture,
			DateTimeStyles.None, out var month) || month.Year is < 2000 or >= 9999)
			throw new Volo.Abp.Validation.AbpValidationException("Choose an ESIC month in MM-yyyy format.");
		return await previewReader.Value.GetAttentionAsync(month);
	}

	[Authorize(EsiPermissions.View)]
	public Task<StatutoryImpactPreviewDto> PreviewAsync(StatutoryImpactPreviewRequestDto input) => ReadPreviewAsync(input, false);

	[Authorize(EsiPermissions.View)]
	public Task<StatutoryImpactPreviewDto> GetTablePopulationAsync(StatutoryImpactPreviewRequestDto input) => ReadPreviewAsync(input, true);

	private async Task<StatutoryImpactPreviewDto> ReadPreviewAsync(StatutoryImpactPreviewRequestDto input, bool allRows)
	{
		await AuthorizationService.CheckAsync(EsiPermissions.View);
		ArgumentNullException.ThrowIfNull(input);
		if (input.ConfigurationDraft != null)
		{
			await AuthorizationService.CheckAsync(EsiPermissions.ConfigureCalculation);
			if (!new EsiConfigurationDraftDtoValidator().Validate(input.ConfigurationDraft).IsValid)
				throw new Volo.Abp.Validation.AbpValidationException("Review the ESIC configuration.");
			input.ConfigurationDraft.CalculationSettings.Validate();
			if (DateTime.ParseExact(input.ConfigurationDraft.EffectiveMonth, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)
				!= DateTime.ParseExact(input.MonthYear, "MM-yyyy", System.Globalization.CultureInfo.InvariantCulture))
				throw new BusinessException(HRErrorCodes.EsiConfigurationInvalidMonth);
		}
		var calculation = await previewReader.Value.CalculateAsync(input.MonthYear, input.ConfigurationDraft);
		return EsiStatutoryPreviewReader.Project(calculation, input, allRows);
	}

	private async Task EnsureHrWideAccessAsync()
	{
		var userId = CurrentUser.Id;
		if (!userId.HasValue)
		{
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);
		}

		var scope = await userScopeService.Value.GetUserScopeAsync(userId.Value);
		if (!HrUserScopeAccess.HasHrWideAccess(scope))
		{
			throw new BusinessException(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);
		}
	}

	private async Task<StatutoryRuleVersion> ResolveRuleAsync(DateTime effectiveOn)
	{
		return (await policyResolver.Value.ResolveAsync(null, effectiveOn)).Rule;
	}

	private async Task<StatutoryEstablishment?> FindEstablishmentAsync() =>
		await establishmentRepository.Value.FindAsync(x => x.SchemeCode == StatutorySchemeCodes.EmployeeStateInsurance);

	private static StatutoryRuleVersionDto MapRule(StatutoryRuleVersion rule) => new()
	{
		Id = rule.Id,
		SchemeCode = rule.SchemeCode,
		JurisdictionCode = rule.JurisdictionCode,
		Version = rule.Version,
		EffectiveFrom = rule.EffectiveFrom,
		EffectiveTo = rule.EffectiveTo,
		EstablishmentThreshold = rule.EstablishmentThreshold,
		StandardWageCeiling = rule.StandardWageCeiling,
		DisabilityWageCeiling = rule.DisabilityWageCeiling,
		EmployeePercentage = rule.EmployeePercentage,
		EmployeeShareDailyWageExemption = rule.EmployeeShareDailyWageExemption,
		EmployerPercentage = rule.EmployerPercentage,
		ExclusionCapPercentage = rule.ExclusionCapPercentage,
		InKindCapPercentage = rule.InKindCapPercentage,
		RoundingPolicy = rule.RoundingPolicy.ToString(),
		SourceUrl = rule.SourceUrl,
		SourceVerifiedOn = rule.SourceVerifiedOn
	};

	private static StatutoryEstablishmentDto MapEstablishment(StatutoryEstablishment value) => new()
	{
		Id = value.Id,
		SchemeCode = value.SchemeCode,
		JurisdictionCode = value.JurisdictionCode,
		RegistrationNumber = value.RegistrationNumber,
		EmployeeCount = value.EmployeeCount,
		CoveredSince = value.CoveredSince,
		BenefitsActiveFrom = value.BenefitsActiveFrom,
		Status = value.Status.ToString(),
		EvidenceReference = value.EvidenceReference,
		ConfirmedByUserId = value.ConfirmedByUserId,
		ConfirmedAt = value.ConfirmedAt,
		CanActivate = value.CanActivate()
	};
}
