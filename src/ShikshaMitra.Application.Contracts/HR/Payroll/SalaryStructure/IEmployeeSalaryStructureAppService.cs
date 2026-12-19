using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.SalaryStructure;

public interface IEmployeeSalaryStructureAppService : IApplicationService
{
	Task<SalaryStructureResponseDto> GetAsync(Guid employeeId);

	Task UpdateAsync(Guid employeeId, UpdateSalaryStructureDto input);
}

