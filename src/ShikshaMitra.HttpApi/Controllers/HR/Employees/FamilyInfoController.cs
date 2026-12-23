using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.FamilyInfo;
using Volo.Abp;
using Volo.Abp.Uow;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Employees;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/employees")]
[Authorize]
public class FamilyInfoController : AbpControllerBase
{
	private readonly IEmployeeFamilyInfoAppService _familyInfoAppService;
	private readonly IEmployeeAuthorizationService _authorizationService;

	public FamilyInfoController(
		IEmployeeFamilyInfoAppService familyInfoAppService,
		IEmployeeAuthorizationService authorizationService)
	{
		_familyInfoAppService = familyInfoAppService;
		_authorizationService = authorizationService;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	[ProducesResponseType(StatusCodes.Status412PreconditionFailed)]
	[ProducesResponseType(StatusCodes.Status428PreconditionRequired)]
	[HttpPut("{employeeId}/family-info")]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	[ProducesResponseType(StatusCodes.Status403Forbidden)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<IActionResult> UpdateAsync(
		[FromRoute, Required] Guid employeeId,
		[FromBody, Required] FamilyInfoRequest request)
	{
		// Acquire before the authorization read so the change tracker cannot cache a stale employee.
		await LazyServiceProvider.LazyGetRequiredService<IEmployeeProfileEditLock>().AcquireAsync(employeeId);
		var current = await _familyInfoAppService.GetEditRevisionAsync(employeeId);
		if (Request.CheckRevision(current) is { } conflict) return conflict;
		await _familyInfoAppService.UpsertAsync(employeeId, request);
		await LazyServiceProvider.LazyGetRequiredService<IUnitOfWorkManager>().Current!.SaveChangesAsync();
		Response.SetRevision(await _familyInfoAppService.GetEditRevisionAsync(employeeId));
		return NoContent();
	}

	[HttpGet("{employeeId}/family-info")]
	[ProducesResponseType(typeof(FamilyInfoResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status403Forbidden)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<FamilyInfoResponse> GetAsync([FromRoute, Required] Guid employeeId)
	{
		await _authorizationService.CheckEmployeeAccessAsync(employeeId);
		var result = await _familyInfoAppService.GetAsync(employeeId);
		Response.SetRevision(EmployeeTabVersion.For(employeeId, result));
		return result;
	}
}
