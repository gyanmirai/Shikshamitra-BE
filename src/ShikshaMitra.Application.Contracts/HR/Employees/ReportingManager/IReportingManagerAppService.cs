using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Employees.ReportingManager;

public interface IReportingManagerAppService : IApplicationService
{
	Task<System.Collections.Generic.List<EmployeeBasicDto>> GetManagerOptionsAsync(string? search = null);
	Task<EmployeeReportingResponseDto> AssignReportingManagerAsync(Guid employeeId, AssignReportingManagerDto input);

	Task<EmployeeReportingResponseDto> GetReportingManagerAsync(Guid employeeId);

	Task<EmployeesByManagerResponseDto> GetEmployeesByManagerAsync(Guid managerId);

	Task<EmployeesByManagerResponseDto> GetMyEmployeesByManagerAsync();
}
