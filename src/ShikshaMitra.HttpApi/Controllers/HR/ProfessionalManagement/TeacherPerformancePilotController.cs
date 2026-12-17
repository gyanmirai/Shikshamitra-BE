using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;
using ShikshaMitra.HR.ProfessionalManagement;

namespace ShikshaMitra.Controllers.HR.ProfessionalManagement;

[ApiController, Authorize, DisableAuditing, RemoteService(Name = "Default")]
[Route("api/hr/professional-management/pilot")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class TeacherPerformancePilotController(ITeacherPerformancePilotAppService pilot) : AbpControllerBase
{
	[HttpPost("start")] public Task<TeacherPilotCommandResult> StartAsync(TeacherPilotCommand input) => pilot.StartAsync(input);
	[HttpGet("context")] public Task<TeacherPilotContextDto> GetContextAsync() => pilot.GetContextAsync();
	[HttpGet("cohort")] public Task<TeacherPilotCohortDto?> GetCohortAsync() => pilot.GetCohortAsync();
	[HttpPut("cohort")] public Task<TeacherPilotCommandResult> SaveCohortAsync(TeacherPilotCohortInput input) => pilot.SaveCohortAsync(input);
	[HttpGet("cohort/years")] public Task<IReadOnlyList<TeacherPilotYearDto>> GetYearsAsync() => pilot.GetYearsAsync();
	[HttpGet("cohort/employee-options")] public Task<PagedResultDto<TeacherPilotEmployeeDto>> GetEmployeeOptionsAsync(
		Guid academicYearId, string? search, [FromQuery] TeacherPilotPageInput page) => pilot.GetEmployeeOptionsAsync(academicYearId, search, page);
	[HttpGet("cohort/members")] public Task<PagedResultDto<TeacherPilotMemberDto>> GetMembersAsync([FromQuery] TeacherPilotPageInput page) => pilot.GetMembersAsync(page);
	[HttpPost("cohort/members")] public Task<TeacherPilotCommandResult> EnrollAsync(TeacherPilotMemberInput input) => pilot.EnrollAsync(input);
	[HttpPost("cohort/members/{id:guid}/reassign-mentor")] public Task<TeacherPilotCommandResult> ReassignAsync(Guid id, TeacherPilotReassignInput input) => pilot.ReassignAsync(id, input);
	[HttpPost("cohort/members/{id:guid}/close")] public Task<TeacherPilotCommandResult> CloseMemberAsync(Guid id, TeacherPilotCommand input) => pilot.CloseMemberAsync(id, input);
	[HttpGet("growth")] public Task<PagedResultDto<TeacherPilotGrowthDto>> GetGrowthAsync([FromQuery] TeacherPilotPageInput page) => pilot.GetGrowthAsync(page);
	[HttpPost("growth/{id:guid}/transition")] public Task<TeacherPilotCommandResult> ChangeGrowthAsync(Guid id, TeacherGrowthInput input) => pilot.ChangeGrowthAsync(id, input);
	[HttpGet("cpd/claims")] public Task<PagedResultDto<TeacherCpdClaimDto>> GetClaimsAsync(bool verify, [FromQuery] TeacherPilotPageInput page) => pilot.GetClaimsAsync(verify, page);
	[HttpPost("cpd/claims")] public Task<TeacherPilotCommandResult> CreateClaimAsync(TeacherCpdClaimInput input) => pilot.CreateClaimAsync(input);
	[HttpPut("cpd/claims/{id:guid}")] public Task<TeacherPilotCommandResult> SaveClaimAsync(Guid id, TeacherCpdClaimInput input) => pilot.SaveClaimAsync(id, input);
	[HttpPost("cpd/claims/{id:guid}/submit")] public Task<TeacherPilotCommandResult> SubmitClaimAsync(Guid id, TeacherPilotCommand input) => pilot.SubmitClaimAsync(id, input);
	[HttpPost("cpd/claims/{id:guid}/decision")] public Task<TeacherPilotCommandResult> DecideClaimAsync(Guid id, TeacherCpdDecisionInput input) => pilot.DecideClaimAsync(id, input);
	[HttpGet("cpd/worksheet")] public Task<TeacherCpdWorksheetDto> GetWorksheetAsync() => pilot.GetWorksheetAsync();
}
