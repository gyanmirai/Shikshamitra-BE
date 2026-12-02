using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.AdmissionAssessments;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[ApiController]
[Authorize(Permissions.View)]
[Route("api/student/enrollment/admissions/assessments/slots")]
public class AdmissionAssessmentSlotsController(IAdmissionAssessmentSlotAppService service) : AbpController
{
	[HttpGet]
	public async Task<Result<PagedResultDto<AdmissionAssessmentSlotDto>>> GetSlotsAsync([FromQuery] AdmissionAssessmentSlotListInput input) =>
		Result.Success(await service.GetSlotsAsync(input));

	[HttpPost, Authorize(Permissions.ManageSessions)]
	public async Task<Result<AdmissionAssessmentSlotDto>> CreateSlotAsync(AdmissionAssessmentSlotInput input) =>
		Result.Success(await service.CreateSlotAsync(input));

	[HttpPut("{id:guid}"), Authorize(Permissions.ManageSessions)]
	public async Task<Result<AdmissionAssessmentSlotDto>> UpdateSlotAsync(Guid id, AdmissionAssessmentSlotInput input) =>
		Result.Success(await service.UpdateSlotAsync(id, input));

	[HttpDelete("{id:guid}"), Authorize(Permissions.Delete)]
	public async Task<Result> DeleteSlotAsync(Guid id, [FromQuery] string? concurrencyStamp)
	{
		await service.DeleteSlotAsync(id, concurrencyStamp);
		return Result.Success();
	}

	[HttpPost("assignments/preview"), Authorize(Permissions.ManageSessions)]
	public async Task<Result<AdmissionAssessmentSessionPreviewDto>> PreviewAssignmentAsync(AdmissionAssessmentSlotAssignmentPreviewInput input) =>
		Result.Success(await service.PreviewAssignmentAsync(input));

	[HttpPost("assignments/occupancy"), Authorize(Permissions.ManageSessions)]
	public async Task<Result<AdmissionAssessmentSlotOccupancyDto>> GetAssignmentOccupancyAsync(AdmissionAssessmentSlotAssignmentPreviewInput input) =>
		Result.Success(await service.GetAssignmentOccupancyAsync(input));

	[HttpPost("assignments/confirm"), Authorize(Permissions.ManageSessions), Authorize(Permissions.Book)]
	public async Task<Result<AdmissionAssessmentSessionConfirmationDto>> ConfirmAssignmentAsync(AdmissionAssessmentSlotAssignmentConfirmInput input) =>
		Result.Success(await service.ConfirmAssignmentAsync(input));
}
