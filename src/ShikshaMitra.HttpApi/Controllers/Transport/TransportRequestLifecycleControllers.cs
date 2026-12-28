using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Transport;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Transport;

[ApiController, Authorize]
[Route("api/mobile/v1/students/{studentId}/transport")]
public class MobileTransportRequestLifecycleController(ITransportCancellationAppService cancellations,
	ITransportRequestDiscussionAppService discussion) : AbpController
{
	[HttpGet("cancellation/requests")]
	public async Task<Result<PagedResultDto<TransportCancellationDto>>> GetCancellations(Guid studentId, [FromQuery] TransportCancellationListInput input) =>
		Result.Success(await cancellations.GetFamilyListAsync(studentId, input));

	[HttpGet("cancellation/requests/{id:guid}")]
	public async Task<Result<TransportCancellationDto>> GetCancellation(Guid studentId, Guid id) =>
		Result.Success(await cancellations.GetFamilyAsync(studentId, id));

	[HttpPost("cancellation/preview")]
	public async Task<Result<TransportCancellationPreviewDto>> PreviewCancellation(Guid studentId, [FromBody] TransportCancellationPreviewInput input) =>
		Result.Success(await cancellations.PreviewFamilyAsync(studentId, input));

	[HttpPost("cancellation/requests")]
	public async Task<Result<TransportCancellationDto>> CreateCancellation(Guid studentId, [FromBody] TransportCancellationCreateInput input) =>
		Result.Success(await cancellations.CreateFamilyAsync(studentId, input));

	[HttpPost("cancellation/requests/{id:guid}/withdraw")]
	public async Task<Result<TransportCancellationDto>> WithdrawCancellation(Guid studentId, Guid id) =>
		Result.Success(await cancellations.WithdrawFamilyAsync(studentId, id));

	[HttpGet("requests/{id:guid}/messages")]
	public async Task<Result<TransportRequestMessagePageDto>> GetMessages(Guid studentId, Guid id, [FromQuery] PagedResultRequestDto input) =>
		Result.Success(await discussion.GetListAsync(id, studentId, false, input));

	[HttpPost("requests/{id:guid}/messages/read")]
	public async Task<Result<bool>> MarkMessagesRead(Guid studentId, Guid id) =>
		Result.Success(await discussion.MarkReadAsync(id, studentId, false));

	[HttpPost("requests/{id:guid}/messages")]
	public async Task<Result<TransportRequestMessageDto>> SendMessage(Guid studentId, Guid id, [FromBody] TransportRequestMessageInput input) =>
		Result.Success(await discussion.SendAsync(id, studentId, false, input));
}

[ApiController, Authorize]
[Route("api/transport/cancellations")]
public class TransportCancellationController(ITransportCancellationAppService service) : AbpController
{
	[HttpGet]
	public async Task<Result<PagedResultDto<TransportCancellationDto>>> GetList([FromQuery] TransportCancellationListInput input) =>
		Result.Success(await service.GetStaffListAsync(input));

	[HttpGet("{id:guid}")]
	public async Task<Result<TransportCancellationDto>> Get(Guid id, [FromQuery] Guid academicYearId) =>
		Result.Success(await service.GetStaffAsync(academicYearId, id));

	[HttpPost("{id:guid}/preview")]
	public async Task<Result<TransportCancellationPreviewDto>> Preview(Guid id, [FromBody] TransportCancellationPreviewInput input) =>
		Result.Success(await service.PreviewStaffAsync(id, input));

	[HttpPost("{id:guid}/decision")]
	public async Task<Result<TransportCancellationDto>> Decide(Guid id, [FromQuery] Guid academicYearId, [FromBody] TransportCancellationDecisionInput input) =>
		Result.Success(await service.DecideStaffAsync(academicYearId, id, input));
}

[ApiController, Authorize]
[Route("api/transport/requests/{id:guid}/messages")]
public class TransportRequestDiscussionController(ITransportRequestDiscussionAppService discussion) : AbpController
{
	[HttpGet]
	public async Task<Result<TransportRequestMessagePageDto>> GetList(Guid id, [FromQuery] PagedResultRequestDto input) =>
		Result.Success(await discussion.GetListAsync(id, null, true, input));

	[HttpPost("read")]
	public async Task<Result<bool>> MarkRead(Guid id) =>
		Result.Success(await discussion.MarkReadAsync(id, null, true));

	[HttpPost]
	public async Task<Result<TransportRequestMessageDto>> Send(Guid id, [FromBody] TransportRequestMessageInput input) =>
		Result.Success(await discussion.SendAsync(id, null, true, input));
}
