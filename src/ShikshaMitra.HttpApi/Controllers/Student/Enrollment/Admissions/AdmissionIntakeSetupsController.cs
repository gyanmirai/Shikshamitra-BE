using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.HttpApi.Controllers.Student.Enrollment.Admissions;

[ApiController, Authorize, Route("api/student/enrollment/admissions/intake-setups")]
public class AdmissionIntakeSetupsController(IAdmissionIntakeSetupAppService service) : AbpController
{
	[HttpGet, Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View)]
	public async Task<Result<List<AdmissionIntakeSetupDto>>> GetListAsync([FromQuery] bool includeArchived = false) =>
		Result.Success(await service.GetListAsync(includeArchived));

	[HttpGet("{id:guid}/usage"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View)]
	public async Task<Result<AdmissionIntakeSetupUsageDto>> GetUsageAsync(Guid id) =>
		Result.Success(await service.GetUsageAsync(id));

}
