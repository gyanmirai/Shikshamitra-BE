using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Identity;

namespace ShikshaMitra.HttpApi.Controllers.Students.Records;

[ApiController, Area("app"), RemoteService(Name = "Default")]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.View)]
[Route("api/students/records/transitions")]
public class StudentRecordTransitionsController(IStudentRecordTransitionAppService service) : AbpController
{
	[HttpGet] public async Task<Result<PagedResultDto<StudentRecordTransitionDto>>> GetListAsync([FromQuery] StudentRecordTransitionQueryDto input) => Result.Success(await service.GetListAsync(input));
	[HttpGet("{id:guid}")] public async Task<Result<StudentRecordTransitionDto>> GetAsync(Guid id) => Result.Success(await service.GetAsync(id));
	[HttpGet("school-exit-summary")]
	public async Task<Result<StudentSchoolExitSummaryDto>> SchoolExitSummaryAsync([FromQuery] Guid studentId, [FromQuery] Guid academicYearId, [FromQuery] string outcome = "Withdraw", [FromQuery] DateTime? effectiveDate = null) => Result.Success(await service.GetSchoolExitSummaryAsync(studentId, academicYearId, outcome, effectiveDate));
	[HttpPost("preview"), Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)]
	public async Task<Result<StudentRecordTransitionPreviewDto>> PreviewAsync(StudentRecordTransitionBatchInput input) => Result.Success(await service.PreviewSchoolExitAsync(input));
	[HttpPost("batches"), Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)]
	public async Task<Result<StudentRecordTransitionBatchResultDto>> SubmitAsync(StudentRecordTransitionBatchInput input) => Result.Success(await service.SubmitSchoolExitBatchAsync(input));
	[HttpPost("{id:guid}/approve"), Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Approve)]
	public async Task<Result<StudentRecordTransitionDto>> ApproveAsync(Guid id, StudentRecordTransitionDecisionDto input) => Result.Success(await service.ApproveAsync(id, input));
	[HttpPost("{id:guid}/reject"), Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Approve)]
	public async Task<Result<StudentRecordTransitionDto>> RejectAsync(Guid id, StudentRecordTransitionDecisionDto input) => Result.Success(await service.RejectAsync(id, input));
	[HttpPost("{id:guid}/cancel"), Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Add)]
	public async Task<Result<StudentRecordTransitionDto>> CancelAsync(Guid id, StudentRecordTransitionDecisionDto input) => Result.Success(await service.CancelAsync(id, input));
	[HttpPost("{id:guid}/apply"), Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Apply)]
	public async Task<Result<StudentRecordTransitionDto>> ApplyAsync(Guid id, StudentRecordTransitionDecisionDto input) => Result.Success(await service.ApplyAsync(id, input));
	[HttpPost("{id:guid}/correct"), Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)]
	public async Task<Result<StudentRecordTransitionPreviewRowDto>> CorrectAsync(Guid id, StudentRecordTransitionCorrectionDto input) => Result.Success(await service.CorrectAsync(id, input));
}
