using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Employees;

[RemoteService(false)]
public class EmployeeIdentifierUniquenessService(IEmployeeRepository employeeRepository)
	: ApplicationService, ITransientDependency
{
	public async Task EnsurePanAndAdharAreUniqueAsync(string? panNo, string? adharNo, Guid? currentEmployeeId = null)
	{
		var duplicate = await employeeRepository.FindDuplicateIdentifiersAsync(CurrentTenant.Id, panNo, adharNo, currentEmployeeId);
		if (duplicate.Pan) throw new BusinessException(HRErrorCodes.EmployeePanAlreadyExists);
		if (duplicate.Adhar) throw new BusinessException(HRErrorCodes.EmployeeAdharAlreadyExists);
	}
}
