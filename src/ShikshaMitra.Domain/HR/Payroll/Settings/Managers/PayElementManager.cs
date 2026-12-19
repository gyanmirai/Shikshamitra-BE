using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;
using Volo.Abp.Guids;

namespace ShikshaMitra.HR.Payroll.Settings;

public class PayElementManager(IPayElementRepository repository, IGuidGenerator guidGenerator) : DomainService
{
	public async Task<PayElement> CreateAsync(
		string code,
		string name,
		PayElementType type,
		bool isEmployeeSpecific,
		bool isDependent,
		PayElement.DependentProperties? dependent,
		bool isVisibleInPaySlip)
	{
		var existingCode = await repository.FirstOrDefaultAsync(e => e.Code == code);
		if (existingCode != null)
		{
			throw new BusinessException("PayElement:CodeExists")
				.WithData("Code", code);
		}

		var existingName = await repository.FirstOrDefaultAsync(e => e.Name == name);
		if (existingName != null)
		{
			throw new BusinessException("PayElement:NameExists")
				.WithData("Name", name);
		}

		return new PayElement(
			id: guidGenerator.Create(),
			tenantId: CurrentTenant.Id,
			code,
			name,
			type,
			isEmployeeSpecific,
			isDependent,
			dependent,
			isVisibleInPaySlip);
	}

	public async Task UpdateAsync(
		PayElement payElement,
		string code,
		string name,
		bool isEmployeeSpecific,
		bool isDependent,
		PayElement.DependentProperties? dependent,
		bool isVisibleInPaySlip)
	{
		var existingName = await repository.FirstOrDefaultAsync(
			e => e.Name == name && e.Id != payElement.Id);

		if (existingName != null)
		{
			throw new BusinessException("PayElement:NameExists")
				.WithData("Name", name);
		}

		var existingCode = await repository.FirstOrDefaultAsync(
			e => e.Code == code && e.Id != payElement.Id);

		if (existingCode != null)
		{
			throw new BusinessException("PayElement:CodeExists")
				.WithData("Code", code);
		}


		payElement.Name = name;
		payElement.Code = code;
		payElement.IsEmployeeSpecific = isEmployeeSpecific;
		payElement.IsDependent = isDependent;
		payElement.Dependent = dependent;
		payElement.IsVisibleInPaySlip = isVisibleInPaySlip;
	}
}