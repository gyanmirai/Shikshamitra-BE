using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsPfRule;
using CompensationPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_CompensationRevisions;

namespace ShikshaMitra.HR.Payroll.Statutory;

[RemoteService(false), Authorize]
public class PfCoverageAppService(IRepository<PfCoverageConfiguration, Guid> configurations,
	IUserScopeService scope, Lazy<IPayrollInputRevisionStore> inputRevisions,
	Lazy<EsiConfigurationPeriodGuard> periods, Lazy<PfEligibilityResolver> eligibility) : ApplicationService, IPfCoverageAppService
{
	[Authorize(Permissions.View)]
	public async Task<PfCoverageSettingsDto> GetAsync()
	{
		await AuthorizationService.CheckAsync(Permissions.View);
		return await ReadAsync();
	}
	[Authorize(CompensationPermissions.Manage)]
	public async Task<PfManagementDto> GetManagementAsync(DateTime effectiveMonth)
	{
		await AuthorizationService.CheckAsync(CompensationPermissions.Manage);
		if (effectiveMonth.Year is < 2000 or >= 9999 || effectiveMonth.Day != 1)
			throw new BusinessException("HR:Payroll:PfCoverageConfigurationInvalid");
		var coverage = await eligibility.Value.GetCoverageAsync(effectiveMonth.Date);
		return new(coverage?.IsHandledExternally == true, coverage?.IsCovered);
	}
	[Authorize(Permissions.Add), UnitOfWork(isTransactional: true)]
	public async Task<PfCoverageSettingsDto> SaveAsync(SavePfCoverageDto input)
	{
		await AuthorizationService.CheckAsync(Permissions.Add);
		if (!await SchoolWideAsync()) throw new BusinessException(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);
		ArgumentNullException.ThrowIfNull(input);
		if (!new SavePfCoverageDtoValidator().Validate(input).IsValid)
			throw new BusinessException("HR:Payroll:PfCoverageConfigurationInvalid");
		await inputRevisions.Value.LockAsync();
		var key = input.IdempotencyKey.ToString("N");
		var evidenceReference = input.EvidenceReference?.Trim() ?? string.Empty;
		var replay = await configurations.FindAsync(x => x.RequestKey == key);
		if (replay != null)
		{
			if (replay.IsCovered != input.IsCovered || replay.IsHandledExternally != input.IsHandledExternally ||
				replay.EffectiveMonth != input.EffectiveMonth.Date ||
				replay.EvidenceReference != evidenceReference)
				throw new BusinessException("HR:Payroll:PfCoverageSaveConflict");
			return await ReadAsync();
		}
		var current = (await configurations.GetListAsync(x => !x.IsCancelled && x.EffectiveMonth <= input.EffectiveMonth))
			.OrderByDescending(x => x.EffectiveMonth).FirstOrDefault();
		if (current?.Id != input.ExpectedConfigurationId) throw new BusinessException("HR:Payroll:PfCoverageSaveConflict");
		// This setting applies only until the next saved one, so later locked months stay as they were.
		var next = (await configurations.GetListAsync(x => !x.IsCancelled && x.EffectiveMonth > input.EffectiveMonth))
			.OrderBy(x => x.EffectiveMonth).FirstOrDefault();
		var localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(Clock.Now, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"));
		if (input.EffectiveMonth.Date < new DateTime(localNow.Year, localNow.Month, 1) &&
			await periods.Value.HasLockedPayrollAsync(input.EffectiveMonth, next?.EffectiveMonth))
			throw new BusinessException(HRErrorCodes.PfCoverageMonthLocked);
		if (current?.EffectiveMonth == input.EffectiveMonth.Date)
		{
			current.Cancel();
			await configurations.UpdateAsync(current, autoSave: true);
		}
		await configurations.InsertAsync(new PfCoverageConfiguration(GuidGenerator.Create(), CurrentTenant.Id,
			input.EffectiveMonth, input.IsCovered, evidenceReference, key, input.IsHandledExternally));
		await periods.Value.InvalidateAsync(input.EffectiveMonth, next?.EffectiveMonth);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await ReadAsync();
	}
	private async Task<bool> SchoolWideAsync() => CurrentUser.Id.HasValue &&
		HrUserScopeAccess.HasHrWideAccess(await scope.GetUserScopeAsync(CurrentUser.Id.Value));
	private async Task<PfCoverageSettingsDto> ReadAsync() => new() {
		HasSchoolWideScope = await SchoolWideAsync(),
		History = (await configurations.GetListAsync()).OrderByDescending(x => x.EffectiveMonth).Select(x => new PfCoverageDto {
			Id = x.Id, EffectiveMonth = x.EffectiveMonth, IsCovered = x.IsCovered, IsHandledExternally = x.IsHandledExternally,
			EvidenceReference = x.EvidenceReference, IsCancelled = x.IsCancelled
		}).ToList()
	};
}
