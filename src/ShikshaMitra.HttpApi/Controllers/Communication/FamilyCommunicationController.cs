using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Communication;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Controllers.Communication;

[Authorize, DisableAuditing, Area("app"), Route("api/communication/suggestions")]
public class FamilySuggestionController(IFamilySuggestionAppService service) : AbpControllerBase
{
	[HttpPost]
	public Task<FamilySuggestionDto> CreateAsync([FromBody] FamilySuggestionInput input) => service.CreateAsync(input);

	[HttpGet("me")]
	public Task<PagedResultDto<FamilySuggestionDto>> GetMineAsync(int skipCount = 0, int maxResultCount = 100) =>
		service.GetMineAsync(skipCount, maxResultCount);

	[HttpGet("me/{id:guid}")]
	public Task<FamilySuggestionDto> GetMineAsync(Guid id) => service.GetMineAsync(id);

	[HttpGet("queue")]
	public Task<PagedResultDto<FamilySuggestionDto>> GetQueueAsync([FromQuery] FamilySuggestionQueueInput input) =>
		service.GetQueueAsync(input);

	[HttpPost("queue/{id:guid}/feedback")]
	public Task<FamilySuggestionDto> SendFeedbackAsync(Guid id, [FromBody] FamilySuggestionFeedbackInput input) =>
		service.SendFeedbackAsync(id, input);

	[HttpGet("queue/{id:guid}")]
	public Task<FamilySuggestionDto> GetQueueAsync(Guid id) => service.GetQueueAsync(id);
}

[Authorize, Area("app"), Route("api/communication/appointments")]
public class FamilyAppointmentController(IFamilyAppointmentAppService service) : AbpControllerBase
{
	[HttpGet("teachers")]
	public async Task<object> GetTeachersAsync(Guid studentId) => new { Items = await service.GetTeachersAsync(studentId) };

	[HttpPost]
	public Task<FamilyAppointmentDto> CreateAsync([FromBody] FamilyAppointmentInput input) => service.CreateAsync(input);

	[HttpGet("me")]
	public Task<PagedResultDto<FamilyAppointmentDto>> GetMineAsync(int skipCount = 0, int maxResultCount = 100) =>
		service.GetMineAsync(skipCount, maxResultCount);

	[HttpGet("me/{id:guid}")]
	public Task<FamilyAppointmentDto> GetMineAsync(Guid id) => service.GetMineAsync(id);

	[HttpPost("{id:guid}/cancel")]
	public Task<FamilyAppointmentDto> CancelAsync(Guid id) => service.CancelAsync(id);

	[HttpGet("worklist")]
	public Task<AppointmentWorklist> GetWorklistAsync([FromQuery] AppointmentWorklistInput input) => service.GetWorklistAsync(input);

	[HttpPost("worklist/{id:guid}/decision")]
	public Task<FamilyAppointmentDto> DecideStaffAsync(Guid id, [FromBody] AppointmentStaffDecisionInput input) =>
		service.DecideStaffAsync(id, input);

	[HttpGet("assigned")]
	public Task<PagedResultDto<FamilyAppointmentDto>> GetAssignedAsync(int skipCount = 0, int maxResultCount = 100) =>
		service.GetAssignedAsync(skipCount, maxResultCount);

	[HttpGet("assigned/{id:guid}")]
	public Task<FamilyAppointmentDto> GetAssignedAsync(Guid id) => service.GetAssignedAsync(id);

	[HttpPost("{id:guid}/decision")]
	public Task<FamilyAppointmentDto> DecideAsync(Guid id, [FromBody] FamilyAppointmentDecisionInput input) =>
		service.DecideAsync(id, input);
}


