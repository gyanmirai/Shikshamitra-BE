using System;
using Microsoft.AspNetCore.Authorization;
using Structure = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.Settings;

[RemoteService(false)]
public class PayElementAppService(IPayElementRepository payElementRepository, PayElementManager payElementManager)
	: CrudAppService<PayElement, PayElementDto, Guid, PagedAndSortedResultRequestDto, CreateUpdatePayElementDto>(
			payElementRepository),
		IPayElementAppService
{
	protected override Task CheckGetPolicyAsync() => AuthorizationService.CheckAsync(Structure.View);
	protected override Task CheckGetListPolicyAsync() => AuthorizationService.CheckAsync(Structure.View);
	protected override Task CheckCreatePolicyAsync() => AuthorizationService.CheckAsync(Structure.Add);
	protected override Task CheckUpdatePolicyAsync() => AuthorizationService.CheckAsync(Structure.Add);
	protected override Task CheckDeletePolicyAsync() => AuthorizationService.CheckAsync(Structure.Delete);

	public override async Task<PayElementDto> CreateAsync(CreateUpdatePayElementDto input)
	{
		await CheckCreatePolicyAsync();
		var payElement = await payElementManager.CreateAsync(
			input.Code,
			input.Name,
			input.Type,
			input.IsEmployeeSpecific,
			input.IsDependent,
			input.Dependent == null
				? null
				: new PayElement.DependentProperties
				{
					ElementId = input.Dependent.ElementId,
					Percentage = input.Dependent.Percentage,
					Amount = input.Dependent.Amount
				},
			input.IsVisibleInPaySlip);

		await payElementRepository.InsertAsync(payElement);

		return ObjectMapper.Map<PayElement, PayElementDto>(payElement);
	}

	public override async Task<PayElementDto> UpdateAsync(Guid id, CreateUpdatePayElementDto input)
	{
		await CheckUpdatePolicyAsync();
		var payElement = await payElementRepository.GetAsync(id);

		await payElementManager.UpdateAsync(
			payElement,
			input.Code,
			input.Name,
			input.IsEmployeeSpecific,
			input.IsDependent,
			input.Dependent == null
				? null
				: new PayElement.DependentProperties
				{
					ElementId = input.Dependent.ElementId,
					Percentage = input.Dependent.Percentage,
					Amount = input.Dependent.Amount
				},
			input.IsVisibleInPaySlip);

		await payElementRepository.UpdateAsync(payElement);

		return ObjectMapper.Map<PayElement, PayElementDto>(payElement);
	}
}