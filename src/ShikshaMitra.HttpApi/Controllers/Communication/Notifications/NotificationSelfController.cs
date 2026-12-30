using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Controllers.Communication.Notifications;

[Authorize, DisableAuditing, Area("app"), RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/notifications/me")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class NotificationSelfController(Lazy<INotificationInboxAppService> inbox, Lazy<INotificationPreferenceAppService> preferences,
	Lazy<IWebPushSubscriptionAppService> push) : AbpControllerBase
{
	[HttpGet("inbox")]
	public Task<PagedResultDto<NotificationInboxItemDto>> GetInboxAsync([FromQuery] GetNotificationInboxInput input, CancellationToken cancellationToken) =>
		inbox.Value.GetListAsync(input, cancellationToken);

	[HttpGet("inbox/{id:guid}/student-record")]
	public Task<StudentNotificationRecordDto> GetStudentRecordAsync(Guid id, CancellationToken cancellationToken) =>
		inbox.Value.GetStudentRecordAsync(id, cancellationToken);

	[HttpGet("inbox/{id:guid}/finance-record")]
	public Task<FinanceNotificationRecordDto> GetFinanceRecordAsync(Guid id, CancellationToken cancellationToken) =>
		inbox.Value.GetFinanceRecordAsync(id, cancellationToken);

	[HttpGet("inbox/{id:guid}/announcement-documents")]
	public Task<IReadOnlyList<AnnouncementNotificationDocumentDto>> GetAnnouncementDocumentsAsync(Guid id, CancellationToken cancellationToken) =>
		inbox.Value.GetAnnouncementDocumentsAsync(id, cancellationToken);

	[HttpGet("inbox/{id:guid}/announcement-documents/{index:int}")]
	public async Task<IActionResult> DownloadAnnouncementDocumentAsync(Guid id, int index, CancellationToken cancellationToken)
	{
		var document = await inbox.Value.DownloadAnnouncementDocumentAsync(id, index, cancellationToken);
		return File(document.Content, document.ContentType, document.FileName);
	}

	[HttpGet("unread-count"), UnreadCountRequestAborted]
	public Task<NotificationUnreadCountDto> GetUnreadCountAsync(CancellationToken cancellationToken)
	{
		// In-process IIS can return a different, already-cancelled token from RequestAborted after disconnect.
		HttpContext.Items[typeof(UnreadCountRequestAbortedAttribute)] = cancellationToken;
		cancellationToken.ThrowIfCancellationRequested();
		return inbox.Value.GetUnreadCountAsync(cancellationToken);
	}

	// Handle the disconnected request before ABP turns cancellation into a server error.
	private sealed class UnreadCountRequestAbortedAttribute : ExceptionFilterAttribute
	{
		public override void OnException(ExceptionContext context)
		{
			var aborted = context.HttpContext.RequestAborted;
			if (!aborted.IsCancellationRequested || context.HttpContext.Response.HasStarted ||
				context.Exception is not OperationCanceledException cancellation)
				return;

			// DbDataReader.ReadAsync can return a pre-cancelled task without retaining the caller's token.
			var cancelledRead = cancellation is TaskCanceledException { Task.IsCanceled: true } &&
				cancellation.CancellationToken == new CancellationToken(true);
			var cancelledAction = context.HttpContext.Items[typeof(UnreadCountRequestAbortedAttribute)] is CancellationToken original &&
				original.IsCancellationRequested && cancellation.CancellationToken == original;
			if (cancellation.CancellationToken != aborted && !cancelledAction && !cancelledRead)
				return;

			context.Result = new StatusCodeResult(StatusCodes.Status499ClientClosedRequest);
			context.ExceptionHandled = true;
		}
	}

	[HttpPost("inbox/{id:guid}/read")]
	public Task<NotificationInboxItemDto> MarkReadAsync(Guid id, CancellationToken cancellationToken) => inbox.Value.MarkReadAsync(id, cancellationToken);

	[HttpPost("inbox/{id:guid}/acknowledge")]
	public Task<NotificationInboxItemDto> AcknowledgeAsync(Guid id, CancellationToken cancellationToken) => inbox.Value.AcknowledgeAsync(id, cancellationToken);

	[HttpGet("preferences")]
	public Task<IReadOnlyList<NotificationPreferenceDto>> GetPreferencesAsync(CancellationToken cancellationToken) => preferences.Value.GetListAsync(cancellationToken);

	[HttpGet("preferences/options")]
	public Task<NotificationPreferenceOptionsDto> GetPreferenceOptionsAsync(CancellationToken cancellationToken) =>
		preferences.Value.GetOptionsAsync(cancellationToken);

	[HttpPut("preferences")]
	public Task<NotificationPreferenceDto> SavePreferencesAsync([FromBody] SaveNotificationPreferenceDto input, CancellationToken cancellationToken) =>
		preferences.Value.SaveAsync(input, cancellationToken);

	[HttpGet("push/public-key")]
	public Task<WebPushPublicKeyDto> GetPushPublicKeyAsync(CancellationToken cancellationToken) => push.Value.GetPublicKeyAsync(cancellationToken);

	[HttpPost("push/subscriptions")]
	public Task<WebPushSubscriptionDto> RegisterPushAsync([FromBody] RegisterWebPushSubscriptionDto input, CancellationToken cancellationToken) =>
		push.Value.RegisterAsync(input, cancellationToken);

	[HttpGet("push/subscriptions/{id:guid}")]
	public Task<WebPushSubscriptionStatusDto> GetPushSubscriptionStatusAsync(Guid id, CancellationToken cancellationToken) =>
		push.Value.GetStatusAsync(id, cancellationToken);

	[HttpDelete("push/subscriptions/{id:guid}")]
	public Task DisablePushAsync(Guid id, CancellationToken cancellationToken) => push.Value.DisableAsync(id, cancellationToken);
}
