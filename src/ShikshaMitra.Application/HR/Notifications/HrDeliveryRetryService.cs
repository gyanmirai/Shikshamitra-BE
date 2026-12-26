using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Notifications;

public sealed class HrDeliveryRetryService(NotificationOutcomeLock outcomeLock, NotificationOutcomeProjector outcomes,
	NotificationDispatchReadiness readiness, IRepository<NotificationDispatch, Guid> dispatches,
	IRepository<NotificationIntent, Guid> intents, IRepository<DeliveryAttempt, Guid> attempts,
	IRepository<CommunicationCampaign, Guid> campaigns, IAsyncQueryableExecuter queries,
	IUnitOfWorkManager units) : ITransientDependency
{
	// Never reconstruct mail from history. Reopen only the original verified
	// dispatch, under the same operation lock used by the shared queue.
	internal async Task RequestAsync(Guid school, Guid id, string token, DateTimeOffset now, CancellationToken ct)
	{
		var owned = (await dispatches.GetQueryableAsync()).Where(x => x.TenantId == school && x.Id == id &&
			!x.IsDeleted && x.Channel == CommunicationChannelType.Email);
		var operationId = await queries.SingleOrDefaultAsync(owned.Select(x => x.CampaignId), ct) ?? throw Review();
		await outcomeLock.AcquireStaffActionAsync(operationId, ct);
		var operation = await queries.SingleOrDefaultAsync((await campaigns.GetQueryableAsync()).Where(x =>
			x.Id == operationId && x.TenantId == school && !x.IsDeleted && x.SourceModule == CommunicationSourceModule.HR &&
			x.CampaignType == NotificationCampaignTypes.HR), ct) ?? throw Review();
		var dispatch = await queries.SingleOrDefaultAsync(owned.Where(x => x.CampaignId == operationId), ct) ?? throw Review();
		if (dispatch.ConcurrencyStamp != token || !NotificationDispatchRetryPolicy.AllowsStaffRetry(operation.Status) ||
			!dispatch.CanRetryDefiniteRejection) throw Review();

		var intent = await queries.SingleOrDefaultAsync((await intents.GetQueryableAsync()).Where(x =>
			x.Id == dispatch.IntentId && x.TenantId == school && !x.IsDeleted && x.CampaignId == operationId &&
			x.RuleId.HasValue && x.Origin == NotificationIntentOrigin.Automatic), ct) ?? throw Review();
		if (!HrNotificationEventKeys.SupportsEmail(intent.EventKey) ||
			!NotificationDispatchRetryPolicy.AllowsStaffRetry(intent.Status, intent.PlanningCompletedAt)) throw Review();

		var attempt = await queries.SingleOrDefaultAsync((await attempts.GetQueryableAsync()).Where(x =>
			x.TenantId == school && !x.IsDeleted && x.Id == dispatch.DeliveryAttemptId && x.CampaignId == operationId &&
			x.NotificationDispatchId == id && x.Channel == dispatch.Channel &&
			x.RecipientSnapshotId == dispatch.RecipientSnapshotId && x.AttemptNumber == dispatch.AttemptNumber), ct);
		if (attempt == null || !NotificationDispatchRetryPolicy.CanRequestStaffRetry(dispatch, attempt)) throw Review();

		var proposed = dispatch.NextAttemptAt > now ? dispatch.NextAttemptAt : now;
		var decision = await readiness.CheckAsync(intent, dispatch, proposed, ct);
		if (decision.ExclusionCode != null || decision.DueAt is not { } due ||
			decision.ExpiresAt <= due || dispatch.ExpiresAt <= due) throw Review();

		dispatch.RetryDefiniteRejection(now, due);
		await dispatches.UpdateAsync(dispatch, cancellationToken: ct);
		await NotificationOutcomeProjector.ReopenIntentAsync(intents, queries, school, dispatch, ct);
		await units.Current!.SaveChangesAsync(ct);
		await outcomes.RefreshLockedAsync(school, operationId, ct);
	}

	private static BusinessException Review() => new(NotificationErrorCodes.RetryRequiresReview);
}
