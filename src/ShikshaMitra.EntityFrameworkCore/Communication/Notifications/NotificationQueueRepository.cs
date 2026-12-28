using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore.Communication.Notifications;

public sealed class NotificationQueueRepository(IDbContextProvider<ShikshaMitraDbContext> contexts,
	ICurrentTenant currentTenant) : INotificationQueueRepository, ITransientDependency
{
	public async Task<bool> IsIdleAsync(CancellationToken cancellationToken)
	{
		var tenantId = RequireTenant();
		return await IsIdleAsync(await contexts.GetDbContextAsync(), tenantId, cancellationToken);
	}

	internal static async Task<bool> IsIdleAsync(DbContext db, Guid tenantId, CancellationToken cancellationToken)
	{
		// One snapshot per school. Include future work, expired leases and unmatched receipts:
		// only a definite absence can skip the authoritative recovery, claim and projection checks.
		var intents = db.Set<NotificationIntent>().Where(i => i.TenantId == tenantId && !i.IsDeleted &&
			(i.Status == NotificationIntentState.Scheduled || i.Status == NotificationIntentState.Ready ||
				i.Status == NotificationIntentState.Processing || i.Status == NotificationIntentState.AwaitingDelivery));
		var dispatches = db.Set<NotificationDispatch>().Where(d => d.TenantId == tenantId && !d.IsDeleted &&
			(d.Status == NotificationDispatchState.Pending || d.Status == NotificationDispatchState.Processing));
		var receipts = db.Set<NotificationProviderEvent>().Where(e => e.TenantId == tenantId && !e.IsDeleted && e.ProcessedAt == null);
		// A campaign can still need projection after all its intents have reached terminal states.
		var campaigns = db.Set<CommunicationCampaign>().Where(c => c.TenantId == tenantId && !c.IsDeleted &&
			(c.Status == CommunicationCampaignStatus.Scheduled || c.Status == CommunicationCampaignStatus.Queued ||
				c.Status == CommunicationCampaignStatus.Sending));
		return !await intents.Select(i => i.Id).Concat(dispatches.Select(d => d.Id))
			.Concat(receipts.Select(e => e.Id)).Concat(campaigns.Select(c => c.Id)).AnyAsync(cancellationToken);
	}

	public async Task<NotificationQueueHealth> ReadHealthAsync(DateTimeOffset now, CancellationToken cancellationToken)
	{
		var tenantId = RequireTenant();
		var context = await contexts.GetDbContextAsync();
		return await NotificationPostgresQueueHealth.ReadAsync(context.Database.GetDbConnection(), tenantId, now, cancellationToken);
	}

	public Task<IReadOnlyList<NotificationQueueClaim>> ClaimIntentsAsync(DateTimeOffset now, int batchSize,
		TimeSpan leaseDuration, CancellationToken cancellationToken, StagingInAppNotificationPilot? pilot = null) =>
		ClaimAsync(NotificationQueueKind.Intent, now, batchSize, leaseDuration, cancellationToken, pilot: pilot);

	public Task<IReadOnlyList<NotificationQueueClaim>> ClaimDispatchesAsync(DateTimeOffset now, int batchSize,
		TimeSpan leaseDuration, CancellationToken cancellationToken, int? maxActivePerChannel = null,
		IReadOnlyList<CommunicationChannelType>? pausedChannels = null, NotificationDispatchPilot? pilot = null) =>
		ClaimAsync(NotificationQueueKind.Dispatch, now, batchSize, leaseDuration, cancellationToken, maxActivePerChannel, pausedChannels, pilot);

	public async Task<bool> RenewDispatchAsync(Guid dispatchId, Guid leaseId, DateTimeOffset now, TimeSpan leaseDuration,
		CancellationToken cancellationToken)
	{
		var tenantId = RequireTenant();
		var context = await contexts.GetDbContextAsync();
		return await NotificationPostgresQueueClaims.RenewDispatchAsync(context.Database.GetDbConnection(),
			context.Database.CurrentTransaction?.GetDbTransaction(), tenantId, dispatchId, leaseId, now, leaseDuration, cancellationToken);
	}

	private async Task<IReadOnlyList<NotificationQueueClaim>> ClaimAsync(NotificationQueueKind kind,
		DateTimeOffset now, int batchSize, TimeSpan leaseDuration, CancellationToken cancellationToken, int? maxActivePerChannel = null,
		IReadOnlyList<CommunicationChannelType>? pausedChannels = null, NotificationDispatchPilot? pilot = null)
	{
		var tenantId = RequireTenant();
		var context = await contexts.GetDbContextAsync();
		return await NotificationPostgresQueueClaims.ClaimAsync(context.Database.GetDbConnection(),
			context.Database.CurrentTransaction?.GetDbTransaction(), tenantId, kind, now,
			batchSize, leaseDuration, cancellationToken, maxActivePerChannel, pausedChannels, pilot);
	}

	private Guid RequireTenant() => currentTenant.Id is Guid tenantId && tenantId != Guid.Empty
		? tenantId : throw new BusinessException(NotificationErrorCodes.TenantRequired);
}
