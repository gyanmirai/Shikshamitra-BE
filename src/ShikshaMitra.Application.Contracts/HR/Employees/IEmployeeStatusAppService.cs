using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Employees;

public interface IEmployeeStatusAppService : IApplicationService
{
	Task<EmployeeStatusResponseDto> ChangeStatusAsync(Guid employeeId, ChangeEmployeeStatusDto input);

	Task<EmployeeStatusDeactivationCheckDto> GetDeactivationCheckAsync(Guid employeeId);

	Task<EmployeeActivationReadinessDto> GetActivationReadinessAsync(Guid employeeId);
}

