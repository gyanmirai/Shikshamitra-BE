using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.AdmissionReviews;
using WorkflowPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows;

namespace ShikshaMitra.HttpApi.Controllers.Student.Enrollment.Admissions;

[ApiController, Authorize, Route("api/student/enrollment/admissions/reviews")]
public class AdmissionReviewsController(IAdmissionReviewAppService service) : AbpController
{
	[HttpGet("queue"), Authorize(Permissions.View)]
	public async Task<Result<PagedResultDto<AdmissionReviewQueueItemDto>>> GetQueueAsync([FromQuery] AdmissionReviewQueueInput input) => Result.Success(await service.GetQueueAsync(input));
	[HttpGet("reviewer-roles"), Authorize(WorkflowPermissions.View)]
	public async Task<Result<List<AdmissionEligibilityRoleDto>>> GetReviewerRolesAsync() => Result.Success(await service.GetReviewerRolesAsync());
	[HttpGet("reviewers")]
	public async Task<Result<List<AdmissionReviewUserDto>>> GetReviewersAsync(string? filter = null, string? role = null) => Result.Success(await service.GetReviewersAsync(filter, role));
}
