using System;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Settings;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using H = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.HR.Payroll.SalaryStructure;

[RemoteService(false)]
public class EmployeeSalaryStructureAppService(
	IEmployeeRepository employeeRepository,
	EmployeeSalaryStructureReadService readService,
	Lazy<EmployeeSalaryStructureUpdateWorkflow> updateWorkflow,
	IEmployeeAuthorizationService access)
	: ApplicationService, IEmployeeSalaryStructureAppService
{
	public async Task<SalaryStructureResponseDto> GetAsync(Guid employeeId)
	{
		await AuthorizationService.CheckAsync(H.Employee_EmployeeList.View);
		await AuthorizationService.CheckAsync(H.PayrollManagement_PayrollStructure.View);
		await access.CheckEmployeeAccessAsync(employeeId, requireOwnership: true);
		await EnsureEmployeeExistsAsync(employeeId);
		return await readService.GetAsync(employeeId);
	}

	public async Task UpdateAsync(Guid employeeId, UpdateSalaryStructureDto input)
	{
		await AuthorizationService.CheckAsync(H.PayrollManagement_PayrollStructure.Add);
		await access.CheckEmployeeModifyAccessAsync(employeeId);
		await EnsureEmployeeExistsAsync(employeeId);
		await updateWorkflow.Value.UpdateAsync(employeeId, input);
	}

	private async Task EnsureEmployeeExistsAsync(Guid employeeId)
	{
		var employee = await employeeRepository.FindAsync(employeeId, includeDetails: false);
		if (employee == null)
		{
			throw new EntityNotFoundException(typeof(Employee), employeeId);
		}
	}
}
