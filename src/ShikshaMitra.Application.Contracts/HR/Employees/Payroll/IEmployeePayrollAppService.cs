using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Employees.Payroll;

public interface IEmployeePayrollAppService : IApplicationService
{
	Task ResolveBankChangeAsync(Guid employeeId, Guid requestId, bool approve);
	Task UpdateProfileDetailsAsync(Guid employeeId, EmployeePayrollProfileDetailsPatch input);
	Task<EmployeePayrollDetailsDto> GetPayrollDetailsAsync(Guid employeeId);
	Task UpdatePayrollDetailsAsync(Guid employeeId, UpdateEmployeePayrollDetailsDto input);
	Task<EmployeePayrollResponse> GetPayrollContractAsync(Guid employeeId);
	Task UpdatePayrollContractAsync(Guid employeeId, PayrollContract input);
}
