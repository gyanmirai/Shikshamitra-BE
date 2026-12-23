using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.WorkExperienceContracts;
using Volo.Abp;
using Volo.Abp.Uow;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Employees;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/employees")]
[Authorize]
public class WorkExperienceController : AbpControllerBase
{
	private readonly IEmployeeWorkExperienceAppService _workExperienceAppService;
	private readonly IEmployeeAuthorizationService _authorizationService;

	public WorkExperienceController(
		IEmployeeWorkExperienceAppService workExperienceAppService,
		IEmployeeAuthorizationService authorizationService)
	{
		_workExperienceAppService = workExperienceAppService;
		_authorizationService = authorizationService;
	}

	[HttpGet("{employeeId}/work-experience")]
	[ProducesResponseType(typeof(List<WorkExperienceContract>), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<List<WorkExperienceContract>> GetAsync([FromRoute, Required] Guid employeeId)
	{
		await _authorizationService.CheckEmployeeAccessAsync(employeeId);
		var result = await _workExperienceAppService.GetAsync(employeeId);
		Response.SetRevision(EmployeeTabVersion.For(employeeId, result));
		return result;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	[ProducesResponseType(StatusCodes.Status412PreconditionFailed)]
	[ProducesResponseType(StatusCodes.Status428PreconditionRequired)]
	[HttpPut("{employeeId}/work-experience")]
	[ProducesResponseType(StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<IActionResult> UpdateAsync(
		[FromRoute, Required] Guid employeeId,
		[FromBody, Required] List<WorkExperienceContract> request)
	{
		// Acquire before the authorization read so the change tracker cannot cache a stale employee.
		await LazyServiceProvider.LazyGetRequiredService<IEmployeeProfileEditLock>().AcquireAsync(employeeId);
		var current = await _workExperienceAppService.GetEditRevisionAsync(employeeId);
		if (Request.CheckRevision(current) is { } conflict) return conflict;
		await _workExperienceAppService.UpsertAsync(employeeId, request);
		await LazyServiceProvider.LazyGetRequiredService<IUnitOfWorkManager>().Current!.SaveChangesAsync();
		Response.SetRevision(await _workExperienceAppService.GetEditRevisionAsync(employeeId));
		return Ok();
	}
}
