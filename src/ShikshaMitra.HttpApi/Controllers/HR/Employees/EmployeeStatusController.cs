using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Status;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Employees;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/employees")]
[Authorize]
public class EmployeeStatusController(IEmployeeStatusAppService employeeStatusAppService) : AbpControllerBase
{
	[HttpGet("{employeeId}/activation-readiness"), SalaryEditorRead]
	[ProducesResponseType(typeof(EmployeeActivationReadinessResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status403Forbidden)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<EmployeeActivationReadinessResponse> GetActivationReadinessAsync(
		[FromRoute, Required] Guid employeeId)
	{
		var result = await employeeStatusAppService.GetActivationReadinessAsync(employeeId);
		return EmployeeStatusContractMapper.ToResponse(result);
	}

	[HttpGet("{employeeId}/status-deactivation-check")]
	[ProducesResponseType(typeof(EmployeeStatusDeactivationCheckResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status403Forbidden)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<EmployeeStatusDeactivationCheckResponse> GetDeactivationCheckAsync(
		[FromRoute, Required] Guid employeeId)
	{
		var result = await employeeStatusAppService.GetDeactivationCheckAsync(employeeId);
		return EmployeeStatusContractMapper.ToResponse(result);
	}

	[HttpPut("{employeeId}/status")]
	[ProducesResponseType(typeof(EmployeeStatusUpdateResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	[ProducesResponseType(StatusCodes.Status403Forbidden)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<EmployeeStatusUpdateResponse> UpdateStatusAsync(
		[FromRoute, Required] Guid employeeId,
		[FromBody, Required] EmployeeStatusUpdateRequest request)
	{
		var dto = EmployeeStatusContractMapper.ToChangeDto(request);
		var result = await employeeStatusAppService.ChangeStatusAsync(employeeId, dto);
		return EmployeeStatusContractMapper.ToResponse(result);
	}
}
