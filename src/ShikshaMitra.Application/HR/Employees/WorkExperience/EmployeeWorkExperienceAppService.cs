using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.Onboarding;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.HR.Employees.WorkExperienceContracts;

[RemoteService(false)]
[Authorize]
public class EmployeeWorkExperienceAppService(
	IEmployeeRepository employeeRepository,
	EmployeeManager employeeManager,
	IEmployeeAuthorizationService employeeAuthorizationService)
	: ApplicationService, IEmployeeWorkExperienceAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View)]
	public async Task<List<WorkExperienceContract>> GetAsync(Guid employeeId)
	{
		await employeeAuthorizationService.CheckEmployeeAccessAsync(employeeId);
		return await ReadAsync(employeeId);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	public async Task<string> GetEditRevisionAsync(Guid employeeId)
	{
		await employeeAuthorizationService.CheckEmployeeModifyAccessAsync(employeeId);
		return EmployeeTabVersion.For(employeeId, await ReadAsync(employeeId));
	}

	private async Task<List<WorkExperienceContract>> ReadAsync(Guid employeeId)
	{
		var employee = await employeeRepository.GetAsync(employeeId)
			?? throw new EntityNotFoundException(typeof(Employee), employeeId);

		return employee.WorkExperiences
			.Select(EmployeeWorkExperienceProjection.ToContract)
			.ToList();
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	public async Task UpsertAsync(Guid employeeId, List<WorkExperienceContract> input)
	{
		await employeeAuthorizationService.CheckEmployeeModifyAccessAsync(employeeId);

		var rows = input.Select(EmployeeWorkExperienceProjection.ToApplicationRow).ToList();
		if (rows.Any(row => row.EndDate?.Date < row.StartDate?.Date))
		{
			throw new BusinessException(HRErrorCodes.WorkExperienceEndDateBeforeStartDate);
		}

		EmployeeApplicationFormMapper.ValidateWorkExperiences(rows, Clock.Now);
		var workExperiences = rows.Select(EmployeeApplicationFormMapper.ToWorkExperience).ToList();

		var employee = await employeeManager.UpdateExperienceInfoByEmployeeIdAsync(
			employeeId,
			workExperiences);

		await employeeRepository.UpdateAsync(employee);
	}
}
