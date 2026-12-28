using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize, RemoteService(false)]
[ExposeServices(typeof(ITransportRequestDiscussionAppService), typeof(TransportRequestDiscussionAppService))]
public class TransportRequestDiscussionAppService(TransportRequestLifecycleAccess access,
	IRepository<TransportRequestMessage, Guid> messages, TransportRequestMessageNotifications notifications,
	IRepository<NotificationInboxItem, Guid> inbox, INotificationPersonalWriteLock writeLock) : ApplicationService, ITransportRequestDiscussionAppService
{
	public virtual async Task<TransportRequestMessagePageDto> GetListAsync(Guid requestId,
		Guid? studentId, bool staff, PagedResultRequestDto input)
	{
		var subject = await access.RequireRequestAsync(requestId, studentId, staff, false);
		if (input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100)
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		var query = (await messages.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			row.RequestId == subject.Id && row.StudentId == subject.StudentId && row.AcademicYearId == subject.AcademicYearId);
		var count = await AsyncExecuter.LongCountAsync(query);
		var page = await AsyncExecuter.ToListAsync(query.OrderByDescending(row => row.CreationTime).ThenByDescending(row => row.Id)
			.Skip(input.SkipCount).Take(input.MaxResultCount));
		var unread = await UnreadAsync(subject);
		var unreadCount = await AsyncExecuter.LongCountAsync(unread);
		var ids = page.Select(row => row.Id).ToArray();
		var unreadIds = (await AsyncExecuter.ToListAsync(unread.Where(row => Enumerable.Contains(ids, row.SourceId)).Select(row => row.SourceId))).ToHashSet();
		return new(count, page.Select(row => Map(row) with { IsUnread = unreadIds.Contains(row.Id) }).ToArray(), unreadCount);
	}

	[UnitOfWork(true)]
	public virtual async Task<bool> MarkReadAsync(Guid requestId, Guid? studentId, bool staff)
	{
		var subject = await access.RequireRequestAsync(requestId, studentId, staff, false);
		var unread = await AsyncExecuter.ToListAsync(await UnreadAsync(subject));
		foreach (var row in unread)
		{
			row.MarkRead(new DateTimeOffset(Clock.Now.ToUniversalTime()));
			await inbox.UpdateAsync(row, autoSave: false);
		}
		return true;
	}

	[UnitOfWork(true)]
	public virtual async Task<TransportRequestMessageDto> SendAsync(Guid requestId, Guid? studentId, bool staff,
		TransportRequestMessageInput input)
	{
		var subject = await access.RequireRequestAsync(requestId, studentId, staff, true);
		if (input.ClientMessageId == Guid.Empty || string.IsNullOrWhiteSpace(input.Text) || input.Text.Length > 2000)
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		var senderId = CurrentUser.Id!.Value;
		await writeLock.AcquireAsync([$"transport-message:{requestId:N}:{senderId:N}:{input.ClientMessageId:N}"], CancellationToken.None);
		var existing = await messages.FindAsync(row => row.TenantId == CurrentTenant.Id && row.RequestId == requestId &&
			row.SenderId == senderId && row.ClientMessageId == input.ClientMessageId);
		if (existing != null)
		{
			if (existing.Text != input.Text.Trim()) throw new BusinessException(TransportErrorCodes.ApplicationDuplicate);
			return Map(existing);
		}
		var senderRole = staff ? "Staff" : await access.RequireFamilyAsync(subject.StudentId);
		return Map(await AddAsync(subject, input.ClientMessageId, input.Text, senderRole));
	}

	internal async Task AddDecisionAsync(RequestSubject subject, string text, bool? notify = null)
	{
		// Existing enrollment/change decisions have configurable workflow notifications. Keep
		// their conversation history without sending a second notice for the same decision.
		await AddAsync(subject, GuidGenerator.Create(), text, "Staff", notify: notify ?? subject.IsCancellation);
	}

	internal async Task AddFamilyActivityAsync(RequestSubject subject, string text, string role, bool notify = true)
	{
		var owned = await access.RequireRequestAsync(subject.Id, subject.StudentId, false, true);
		var senderRole = await access.RequireFamilyAsync(owned.StudentId);
		if (!string.Equals(role, senderRole, StringComparison.OrdinalIgnoreCase))
			throw new BusinessException(TransportErrorCodes.MemberSourceInvalid);
		await AddAsync(owned, GuidGenerator.Create(), text, senderRole, notify);
	}

	private async Task<TransportRequestMessage> AddAsync(RequestSubject subject, Guid clientId, string text, string role, bool notify = true)
	{
		var name = string.Join(" ", new[] { CurrentUser.Name, CurrentUser.SurName }.Where(value => !string.IsNullOrWhiteSpace(value)));
		if (string.IsNullOrWhiteSpace(name)) name = CurrentUser.UserName ?? role;
		var message = new TransportRequestMessage(GuidGenerator.Create(), CurrentTenant.Id!.Value, subject.AcademicYearId,
			subject.StudentId, subject.Id, CurrentUser.Id!.Value, clientId, name, role, text);
		await messages.InsertAsync(message, autoSave: true);
		if (notify) await notifications.NotifyAsync(subject, message);
		return message;
	}

	private async Task<IQueryable<NotificationInboxItem>> UnreadAsync(RequestSubject subject)
	{
		var messageIds = (await messages.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			row.RequestId == subject.Id && row.StudentId == subject.StudentId && row.AcademicYearId == subject.AcademicYearId).Select(row => row.Id);
		return (await inbox.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id && row.UserId == CurrentUser.Id &&
			row.SourceType == NotificationInboxItem.TransportRequestMessageSource && !row.ReadAt.HasValue && messageIds.Contains(row.SourceId));
	}

	private static TransportRequestMessageDto Map(TransportRequestMessage row) => new(row.Id, row.RequestId,
		row.SenderId, row.SenderName, row.SenderRole, row.Text, row.CreationTime);
}
