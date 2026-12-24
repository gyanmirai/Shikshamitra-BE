using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.ProfessionalManagement;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Controllers.HR.ProfessionalManagement;

[ApiController, Area("app"), Authorize, DisableAuditing, RemoteService(Name = "Default")]
[Route("api/hr/professional-management/appraisals")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public partial class AppraisalController(IAppraisalAppService service) : AbpControllerBase
{
	[HttpGet("years")]
	public Task<IReadOnlyList<AppraisalYearDto>> GetYearsAsync() => service.GetYearsAsync();

	[HttpGet("staff")]
	public Task<PagedResultDto<AppraisalStaffDto>> GetStaffAsync([FromQuery] AppraisalStaffListInput input) => service.GetStaffAsync(input);

	[HttpPost("cycles")]
	public Task<AppraisalResultDto> LaunchAsync(AppraisalCycleInput input) => service.LaunchAsync(input);

	[HttpPost("cycles/{id:guid}/assignments")]
	public Task<AppraisalResultDto> AddAssignmentsAsync(Guid id, AppraisalAssignmentsInput input) =>
		service.AddAssignmentsAsync(id, input);

	[HttpGet("reviews")]
	public Task<PagedResultDto<AppraisalSummaryDto>> GetReviewsAsync([FromQuery] AppraisalReviewListInput input) => service.GetReviewsAsync(input);

	[HttpGet("reviews/{id:guid}")]
	public Task<AppraisalDetailDto> GetReviewAsync(Guid id) => service.GetReviewAsync(id);

	[HttpPost("reviews/{id:guid}/reassign")]
	public Task<AppraisalResultDto> ReassignAsync(Guid id, AppraisalReassignmentInput input) =>
		service.ReassignAsync(id, input);

	[HttpPost("reviews/{id:guid}/reflect")]
	public Task<AppraisalResultDto> ReflectAsync(Guid id, AppraisalReflectionInput input) =>
		service.ReflectAsync(id, input);

	[HttpPost("reviews/{id:guid}/review")]
	public Task<AppraisalResultDto> ReviewAsync(Guid id, AppraisalReviewInput input) =>
		service.ReviewAsync(id, input);

	[HttpPost("reviews/{id:guid}/approve")]
	public Task<AppraisalResultDto> ApproveAsync(Guid id, AppraisalApprovalInput input) =>
		service.ApproveAsync(id, input);

	[HttpPost("reviews/{id:guid}/contribute")]
	public Task<AppraisalResultDto> ContributeAsync(Guid id, AppraisalContributionInput input) =>
		service.ContributeAsync(id, input);

	[HttpPost("reviews/{id:guid}/follow-up")]
	public Task<AppraisalResultDto> FollowUpAsync(Guid id, AppraisalFollowUpInput input) =>
		service.FollowUpAsync(id, input);

	[HttpPost("reviews/{id:guid}/publish")]
	public Task<AppraisalResultDto> PublishAsync(Guid id, AppraisalCommand input) =>
		service.PublishAsync(id, input);

	[HttpPost("reviews/{id:guid}/respond")]
	public Task<AppraisalResultDto> RespondAsync(Guid id, AppraisalResponseInput input) =>
		service.RespondAsync(id, input);

	[HttpPost("reviews/{id:guid}/resolve")]
	public Task<AppraisalResultDto> ResolveAsync(Guid id, AppraisalResolutionInput input) =>
		service.ResolveAsync(id, input);
}
