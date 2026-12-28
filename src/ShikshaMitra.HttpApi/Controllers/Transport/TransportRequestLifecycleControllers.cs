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
public class MobileTransportRequestLifecycleController(ITransportRequestDiscussionAppService discussion) : AbpController
{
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
