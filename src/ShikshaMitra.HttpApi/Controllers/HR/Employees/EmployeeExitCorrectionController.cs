using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Identity;

namespace ShikshaMitra.Controllers.HR.Employees;

[Area("app")]
[Route("api/employees/{employeeId:guid}/exit-corrections")]
[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View)]
public class EmployeeExitCorrectionController(IEmployeeExitCorrectionAppService corrections) : AbpControllerBase
{
	[HttpGet("impact")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	public virtual Task<EmployeeExitImpactDto> GetImpactAsync(
		[FromRoute] Guid employeeId, [FromQuery, BindRequired] DateOnly lastDay) =>
		corrections.GetImpactAsync(employeeId, lastDay);

	[HttpGet]
	public virtual Task<List<EmployeeExitCorrectionDto>> GetListAsync([FromRoute] Guid employeeId) =>
		corrections.GetListAsync(employeeId);

	[HttpPost]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	public virtual Task<EmployeeExitCorrectionDto> RequestAsync(
		[FromRoute] Guid employeeId, [FromBody, Required] RequestEmployeeExitCorrectionDto input) =>
		corrections.RequestAsync(employeeId, input);

	[HttpPost("{id:guid}/decision")]
	public virtual Task<EmployeeExitCorrectionDto> DecideAsync(
		[FromRoute] Guid employeeId, [FromRoute] Guid id, [FromBody, Required] DecideEmployeeExitCorrectionDto input) =>
		corrections.DecideAsync(employeeId, id, input);

	[HttpPost("restore-sign-in")]
	[Authorize(IdentityPermissions.Users.Update)]
	public virtual Task RestoreSignInAsync([FromRoute] Guid employeeId) => corrections.RestoreSignInAsync(employeeId);
}
