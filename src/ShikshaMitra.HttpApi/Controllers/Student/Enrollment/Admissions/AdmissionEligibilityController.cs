using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using Volo.Abp.AspNetCore.Mvc;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.AdmissionEligibility;
using WorkflowPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[ApiController, Authorize]
[Route("api/student/enrollment/admissions/eligibility")]
public class AdmissionEligibilityController(IAdmissionEligibilityAppService service) : AbpController
{
	[HttpGet("reviewer-roles"), Authorize(WorkflowPermissions.View)]
	public async Task<Result<List<AdmissionEligibilityRoleDto>>> GetReviewerRolesAsync() => Result.Success(await service.GetReviewerRolesAsync());
}
