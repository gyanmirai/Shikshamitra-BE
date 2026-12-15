using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Timing;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false)]
public sealed class StudentNotificationDeliveryGuard(INotificationPersonalWriteLock locks, NotificationDispatchReadiness readiness,
	IRepository<NotificationIntent, Guid> intents, IAsyncQueryableExecuter queries, IClock clock) : ITransientDependency
{
	internal Task<string?> RecheckAsync(Guid tenantId, Guid studentId, NotificationDispatch dispatch,
		DateTimeOffset now, CancellationToken cancellationToken) =>
		RecheckLockedAsync(tenantId, StudentNotificationCapture.StudentLock(studentId), dispatch, now, cancellationToken);

	internal Task<string?> RecheckRegisterAsync(Guid tenantId, Guid divisionId, string revision, NotificationDispatch dispatch,
		CancellationToken cancellationToken)
	{
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		var window = StudentRegisterReminderWindow.From(now);
		return window.Revision == revision
			? RecheckLockedAsync(tenantId, StudentRegisterReminderWindow.LockKey(divisionId, window.Date), dispatch, null, cancellationToken)
			: Task.FromResult<string?>(NotificationErrorCodes.SourceUnavailable);
	}

	private async Task<string?> RecheckLockedAsync(Guid tenantId, string key, NotificationDispatch dispatch,
		DateTimeOffset? readAt, CancellationToken cancellationToken)
	{
		await locks.AcquireAsync([key], cancellationToken);
		var now = readAt ?? new DateTimeOffset(clock.Now.ToUniversalTime());
		var intent = await queries.FirstOrDefaultAsync((await intents.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
			x.Id == dispatch.IntentId && x.CampaignId == dispatch.CampaignId && x.Status == NotificationIntentState.AwaitingDelivery),
			cancellationToken);
		if (intent == null) return NotificationErrorCodes.SourceUnavailable;
		var decision = await readiness.CheckAsync(intent, dispatch, now, cancellationToken);
		return decision.ExclusionCode ?? (decision.Payload == null || decision.DueAt > now ? NotificationErrorCodes.RecipientIneligible : null);
	}
}
