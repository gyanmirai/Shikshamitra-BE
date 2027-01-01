using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Employees;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/employees")]
[Authorize]
public class PayrollController : AbpControllerBase
{
	[HttpPost("{employeeId}/payroll/bank-changes/{requestId:guid}/decision")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	public virtual async Task<IActionResult> DecideBankChangeAsync(
		[FromRoute] Guid employeeId, [FromRoute] Guid requestId, [FromBody, Required] bool? approve)
	{
		await _payrollAppService.ResolveBankChangeAsync(employeeId, requestId, approve!.Value);
		return NoContent();
	}

	[HttpPatch("{employeeId}/payroll/profile-details")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	public virtual async Task<IActionResult> UpdateProfileDetailsAsync(
		[FromRoute, Required] Guid employeeId,
		[FromBody, Required] EmployeePayrollProfileDetailsPatch request)
	{
		await _payrollAppService.UpdateProfileDetailsAsync(employeeId, request);
		return NoContent();
	}

	private readonly IEmployeePayrollAppService _payrollAppService;
	private readonly IEmployeeAuthorizationService _authorizationService;

	public PayrollController(
		IEmployeePayrollAppService payrollAppService,
		IEmployeeAuthorizationService authorizationService)
	{
		_payrollAppService = payrollAppService;
		_authorizationService = authorizationService;
	}

	[HttpGet("{employeeId}/payroll")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.View)]
	[ProducesResponseType(typeof(EmployeePayrollResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status403Forbidden)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<EmployeePayrollResponse> GetAsync([FromRoute, Required] Guid employeeId)
	{
		await _authorizationService.CheckEmployeeAccessAsync(employeeId, requireOwnership: true);
		return await _payrollAppService.GetPayrollContractAsync(employeeId);
	}

	[HttpPut("{employeeId}/payroll")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add)]
	[ProducesResponseType(StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status403Forbidden)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<IActionResult> UpdateAsync(
		[FromRoute, Required] Guid employeeId,
		[FromBody, Required] PayrollContract request)
	{
		await _authorizationService.CheckEmployeeModifyAccessAsync(employeeId);
		await _payrollAppService.UpdatePayrollContractAsync(employeeId, request);
		return Ok();
	}
}
