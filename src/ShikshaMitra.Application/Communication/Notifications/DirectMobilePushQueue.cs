using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Communication.Notifications;

[RemoteService(false), DisableAuditing]
public sealed class DirectMobilePushQueue(ICurrentTenant tenant, IUnitOfWorkManager units, IClock clock,
	IRepository<DirectMobilePushDelivery, Guid> deliveries, IRepository<NotificationInboxItem, Guid> inbox,
	IRepository<MobilePushSubscription, Guid> subscriptions, IAsyncQueryableExecuter queries,
	INotificationPersonalWriteLock writeLock, FcmConfiguration configuration, FcmProviderClient provider,
	IDataProtectionProvider protection, IdentityUserManager users, IUserClaimsPrincipalFactory<IdentityUser> principals,
	ICurrentPrincipalAccessor principalAccessor, NotificationInboxAppService visibility, IConfiguration workerConfiguration) : ITransientDependency
{
	private sealed record Target(Guid InboxId, Guid InstallationId, Guid SubscriptionId, string Stamp, string Token,
		FcmSettings Settings, DateTimeOffset ExpiresAt)
	{
		public override string ToString() => nameof(Target);
	}

	public async Task RunAsync(Guid tenantId, int batchSize, CancellationToken cancellationToken)
	{
		if (tenant.Id != tenantId || units.Current != null || NotificationQueueWorkerConfiguration.IsPilotConfigured(workerConfiguration) ||
			NotificationQueueWorkerConfiguration.IsSchoolPaused(workerConfiguration, tenantId) ||
			NotificationQueueWorkerConfiguration.ReadPausedChannels(workerConfiguration, tenantId).Contains(CommunicationChannelType.MobilePush) ||
			!bool.TryParse(workerConfiguration["Notifications:MobilePush:Enabled"], out var enabled) || !enabled) return;
		if (batchSize is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(batchSize));
		System.Collections.Generic.List<Guid> ids;
		using (var read = units.Begin(requiresNew: true, isTransactional: false))
		{
			var now = Now().UtcDateTime;
			ids = await queries.ToListAsync((await deliveries.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
				!x.IsDeleted && (x.Status == NotificationDispatchState.Pending || x.Status == NotificationDispatchState.Processing) &&
				x.NextAttemptAt <= now).OrderBy(x => x.NextAttemptAt).ThenBy(x => x.Id).Take(batchSize).Select(x => x.Id), cancellationToken);
			await read.CompleteAsync(cancellationToken);
		}
		foreach (var id in ids)
		{
			var target = await ClaimAsync(tenantId, id, cancellationToken);
			if (target == null) continue;
			var ttl = (int)Math.Max(0, Math.Min(3600, (target.ExpiresAt - Now()).TotalSeconds));
			var result = await provider.SendAsync(target.Settings, target.Token, target.InboxId, ttl, cancellationToken);
			await CompleteAsync(tenantId, id, target, result, cancellationToken);
		}
	}

	private async Task<Target?> ClaimAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
	{
		using var unit = units.Begin(requiresNew: true, isTransactional: true);
		await writeLock.AcquireAsync([$"direct-mobile-push:{id:N}"], cancellationToken);
		var row = await deliveries.FindAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken: cancellationToken);
		var now = Now();
		if (row == null || row.NextAttemptAt > now.UtcDateTime || row.Status is not (NotificationDispatchState.Pending or NotificationDispatchState.Processing)) return null;
		if (row.Status == NotificationDispatchState.Processing || row.ExpiresAt <= now.UtcDateTime)
		{
			row.Complete(row.Status == NotificationDispatchState.Processing ? NotificationDispatchState.UnknownAcceptance : NotificationDispatchState.Skipped,
				null, row.Status == NotificationDispatchState.Processing ? "UnknownAcceptance" : "SourceExpired");
			await unit.CompleteAsync(cancellationToken);
			return null;
		}
		var item = await inbox.FindAsync(x => x.Id == row.InboxItemId && x.TenantId == tenantId && x.DispatchId == null, cancellationToken: cancellationToken);
		var subscription = await subscriptions.FindAsync(x => x.Id == row.SubscriptionId && x.TenantId == tenantId && x.IsEnabled && !x.IsDeleted,
			cancellationToken: cancellationToken);
		var settings = item == null ? null : configuration.Read(tenantId, item.UserId, item.SourceType);
		Target? target = null;
		if (item != null && subscription != null && subscription.UserId == item.UserId && settings != null && await CanViewAsync(item, tenantId, cancellationToken))
		{
			try
			{
				var token = protection.CreateProtector("Notifications.MobilePush.Token.v1", tenantId.ToString("N"), item.UserId.ToString("N"),
					subscription.InstallationId.ToString("N")).Unprotect(subscription.ProtectedToken);
				target = new(item.Id, subscription.InstallationId, subscription.Id, subscription.ConcurrencyStamp, token, settings,
					new DateTimeOffset(DateTime.SpecifyKind(row.ExpiresAt, DateTimeKind.Utc)));
			}
			catch (CryptographicException) { /* An unusable installation cannot receive this item. */ }
		}
		if (target == null) row.Complete(NotificationDispatchState.Skipped, null, "MobilePushSubscriptionOrRecipientUnavailable");
		else row.Begin(now);
		await unit.CompleteAsync(cancellationToken);
		return target;
	}

	private async Task<bool> CanViewAsync(NotificationInboxItem item, Guid tenantId, CancellationToken cancellationToken)
	{
		var user = await users.FindByIdAsync(item.UserId.ToString());
		if (user is not { IsActive: true } || user.TenantId != tenantId || user.LockoutEnabled && user.LockoutEnd > Now()) return false;
		using var actor = principalAccessor.Change(await principals.CreateAsync(user));
		try { return await visibility.CanDeliverDirectAsync(item.Id, cancellationToken); }
		catch (AbpAuthorizationException) { return false; }
	}

	private async Task CompleteAsync(Guid tenantId, Guid id, Target target, FcmProviderResult result, CancellationToken cancellationToken)
	{
		using var unit = units.Begin(requiresNew: true, isTransactional: true);
		await writeLock.AcquireAsync([$"direct-mobile-push:{id:N}"], cancellationToken);
		var row = await deliveries.FindAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken: cancellationToken);
		if (row?.Status != NotificationDispatchState.Processing) return;
		if (result.InvalidToken)
		{
			await writeLock.AcquireMobileInstallationAsync(target.InstallationId, cancellationToken);
			var subscription = await subscriptions.FindAsync(x => x.Id == target.SubscriptionId && x.TenantId == tenantId && x.IsEnabled,
				cancellationToken: cancellationToken);
			if (subscription != null && subscription.ConcurrencyStamp == target.Stamp) subscription.Disable();
		}
		var outcome = result.Outcome;
		var now = Now();
		var delay = TimeSpan.FromMinutes(new[] { 1, 5, 15, 60 }[Math.Clamp(row.AttemptNumber - 1, 0, 3)]);
		if (outcome.RetryAfter > delay) delay = outcome.RetryAfter.Value;
		DateTimeOffset? retry = outcome.IsTransient && row.AttemptNumber < 4 && delay < target.ExpiresAt - now ? now.Add(delay) : null;
		row.Complete(outcome.Acceptance switch {
			NotificationProviderAcceptance.Accepted => NotificationDispatchState.ProviderAccepted,
			NotificationProviderAcceptance.Rejected => NotificationDispatchState.Failed,
			_ => NotificationDispatchState.UnknownAcceptance
		}, NotificationDispatcher.SafeProviderId(outcome.ProviderMessageId, CommunicationChannelType.MobilePush), outcome.ErrorCode, retry);
		await unit.CompleteAsync(cancellationToken);
	}

	private DateTimeOffset Now() => new(clock.Now.ToUniversalTime());
}
