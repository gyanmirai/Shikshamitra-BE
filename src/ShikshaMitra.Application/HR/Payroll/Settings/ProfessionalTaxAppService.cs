using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsProfessionalTax;

namespace ShikshaMitra.HR.Payroll.Settings;

[RemoteService(false)]
public class ProfessionalTaxAppService(
	IProfessionalTaxRepository professionalTaxRepository,
	PayrollStatutoryRuleInvalidator statutoryRuleInvalidator,
	IPayrollInputRevisionStore inputRevisions)
	: CrudAppService<ProfessionalTax, ProfessionalTaxDto, Guid, PagedAndSortedResultRequestDto, CreateUpdateProfessionalTaxDto>(professionalTaxRepository),
		IProfessionalTaxAppService
{
	protected override Task CheckGetPolicyAsync() => AuthorizationService.CheckAsync(Permissions.View);
	protected override Task CheckGetListPolicyAsync() => AuthorizationService.CheckAsync(Permissions.View);
	protected override Task CheckCreatePolicyAsync() => AuthorizationService.CheckAsync(Permissions.Add);
	protected override Task CheckUpdatePolicyAsync() => AuthorizationService.CheckAsync(Permissions.Add);
	protected override Task CheckDeletePolicyAsync() => AuthorizationService.CheckAsync(Permissions.Delete);

	[UnitOfWork(isTransactional: true)]
	public override async Task<ProfessionalTaxDto> CreateAsync(CreateUpdateProfessionalTaxDto input)
	{
		await CheckCreatePolicyAsync();
		ArgumentNullException.ThrowIfNull(input);
		// Hold the same tenant fence used by SaveChanges before checking the candidate range.
		await inputRevisions.LockAsync();
		await EnsureNoOverlapAsync(input);
		var entity = new ProfessionalTax(
			GuidGenerator.Create(), CurrentTenant.Id, input.JurisdictionCode, input.EffectiveFrom,
			input.EffectiveTo, input.FromSalary, input.ToSalary, input.TaxAmount, input.IsActive,
			input.DeductInCessationMonth);
		await Repository.InsertAsync(entity, autoSave: true);
		await statutoryRuleInvalidator.InvalidateProfessionalTaxAsync();
		return ObjectMapper.Map<ProfessionalTax, ProfessionalTaxDto>(entity);
	}

	[UnitOfWork(isTransactional: true)]
	public override async Task<ProfessionalTaxDto> UpdateAsync(Guid id, CreateUpdateProfessionalTaxDto input)
	{
		await CheckUpdatePolicyAsync();
		ArgumentNullException.ThrowIfNull(input);
		await inputRevisions.LockAsync();
		await EnsureNoOverlapAsync(input, id);
		var entity = await Repository.GetAsync(id);
		entity.Update(
			input.JurisdictionCode, input.EffectiveFrom, input.EffectiveTo, input.FromSalary,
			input.ToSalary, input.TaxAmount, input.IsActive, input.DeductInCessationMonth);
		await Repository.UpdateAsync(entity, autoSave: true);
		await statutoryRuleInvalidator.InvalidateProfessionalTaxAsync();
		return ObjectMapper.Map<ProfessionalTax, ProfessionalTaxDto>(entity);
	}

	public override async Task DeleteAsync(Guid id)
	{
		await base.DeleteAsync(id);
		await statutoryRuleInvalidator.InvalidateProfessionalTaxAsync();
	}

	private async Task EnsureNoOverlapAsync(CreateUpdateProfessionalTaxDto input, Guid? excludedId = null)
	{
		if (!input.IsActive)
		{
			return;
		}

		var jurisdiction = input.JurisdictionCode.Trim().ToUpperInvariant();
		var overlappingSlabs = (await Repository.GetQueryableAsync()).Where(x =>
			x.Id != excludedId && x.IsActive && x.JurisdictionCode == jurisdiction &&
			(input.EffectiveTo == null || x.EffectiveFrom <= input.EffectiveTo) &&
			(x.EffectiveTo == null || input.EffectiveFrom <= x.EffectiveTo) &&
			(input.ToSalary == null || x.FromSalary <= input.ToSalary) &&
			(x.ToSalary == null || input.FromSalary <= x.ToSalary));
		if (await AsyncExecuter.AnyAsync(overlappingSlabs))
		{
			throw new BusinessException("HR:Payroll:ProfessionalTaxSlabOverlap")
				.WithData("jurisdictionCode", jurisdiction);
		}
	}
}
