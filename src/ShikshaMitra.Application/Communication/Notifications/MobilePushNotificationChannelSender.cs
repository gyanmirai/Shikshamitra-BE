using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.Communication.Notifications;

[RemoteService(false), DisableAuditing, ExposeServices(typeof(INotificationChannelSender))]
public sealed class MobilePushNotificationChannelSender(ICurrentTenant tenant, IUnitOfWorkManager units, IClock clock,
	FcmConfiguration configuration, FcmProviderClient provider, MobilePushDispatchTargets targets, NotificationDispatchPayloadProtector payloads,
	IDataProtectionProvider protection, INotificationPersonalWriteLock writeLock, IRepository<NotificationDispatch, Guid> dispatches,
	IRepository<NotificationIntent, Guid> intents, IRepository<MobilePushSubscription, Guid> subscriptions,
	IRepository<IdentityUser, Guid> users, IAsyncQueryableExecuter queries) : INotificationChannelSender, ITransientDependency
{
	public CommunicationChannelType Channel => CommunicationChannelType.MobilePush;

	public async Task<NotificationChannelSendResult> SendAsync(NotificationChannelSendRequest input, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (tenant.Id is not Guid tenantId || tenantId == Guid.Empty) throw new BusinessException(NotificationErrorCodes.TenantRequired);
		if (units.Current != null) throw new BusinessException(NotificationErrorCodes.StateConflict);
		if (input.Channel != Channel || input.ProviderSettingId != Guid.Empty || input.Recipient?.UserId is not Guid userId ||
			!Guid.TryParseExact(input.Destination, "N", out var subscriptionId)) return Reject(NotificationErrorCodes.RecipientIneligible);

		string token, stamp;
		Guid installationId, inboxId;
		FcmSettings settings;
		DateTimeOffset? expiresAt;
		using (var read = units.Begin(requiresNew: true, isTransactional: false))
		{
			var now = Now();
			var dispatch = await queries.FirstOrDefaultAsync((await dispatches.GetQueryableAsync()).Where(x =>
				x.TenantId == tenantId && x.Id == input.DispatchId && !x.IsDeleted && x.Channel == Channel &&
				x.TemplateRevisionId == input.TemplateRevisionId && x.DeduplicationKey == input.IdempotencyKey &&
				x.AttemptNumber == input.AttemptNumber && x.ProviderSettingId == null && x.Status == NotificationDispatchState.Processing &&
				x.IoStartedAt != null && x.LeaseId != null && x.LeaseId == x.IoLeaseId && x.LeaseExpiresAt > now), cancellationToken);
			if (dispatch == null) return Reject("MobilePushDispatchUnavailable");
			expiresAt = dispatch.ExpiresAt;
			if (input.ExpiresAt.HasValue && (!expiresAt.HasValue || input.ExpiresAt < expiresAt)) expiresAt = input.ExpiresAt;
			if (expiresAt <= now) return Reject("SourceExpired");
			var intent = await queries.FirstOrDefaultAsync((await intents.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
				x.Id == dispatch.IntentId && !x.IsDeleted && x.Status == NotificationIntentState.AwaitingDelivery), cancellationToken);
			if (intent == null) return Reject(NotificationErrorCodes.SourceUnavailable);
			var configured = configuration.Read(tenantId, userId, intent.EventKey);
			if (configured == null) return Reject(NotificationErrorCodes.ProviderUnavailable);
			settings = configured;
			try
			{
				var payload = payloads.Unprotect(dispatch);
				if (payload.Recipient != input.Recipient || payload.Destination != input.Destination || payload.InboxItemId is not Guid item ||
					!await targets.IsAvailableAsync(tenantId, intent, payload, cancellationToken)) return Reject("MobilePushSubscriptionUnavailable");
				inboxId = item;
				var active = await queries.AnyAsync((await users.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.Id == userId &&
					!x.IsDeleted && x.IsActive && (!x.LockoutEnabled || !x.LockoutEnd.HasValue || x.LockoutEnd <= now)), cancellationToken);
				if (!active) return Reject(NotificationErrorCodes.RecipientIneligible);
				var row = await targets.FindAsync(tenantId, userId, subscriptionId, cancellationToken);
				if (row == null) return Reject("MobilePushSubscriptionUnavailable");
				installationId = row.InstallationId;
				stamp = row.ConcurrencyStamp;
				token = protection.CreateProtector("Notifications.MobilePush.Token.v1", tenantId.ToString("N"), userId.ToString("N"),
					installationId.ToString("N")).Unprotect(row.ProtectedToken);
			}
			catch (CryptographicException) { return Reject(NotificationErrorCodes.PushSubscriptionInvalid); }
			catch (BusinessException error) when (error.Code == "DispatchPayloadInvalid") { return Reject("DispatchPayloadInvalid"); }
			await read.CompleteAsync(cancellationToken);
		}

		var remaining = expiresAt - Now();
		if (remaining <= TimeSpan.Zero) return Reject("SourceExpired");
		var result = await provider.SendAsync(settings, token, inboxId, (int)Math.Min(remaining?.TotalSeconds ?? 3600, 3600), cancellationToken);
		if (result.InvalidToken)
		{
			using var write = units.Begin(requiresNew: true, isTransactional: true);
			await writeLock.AcquireMobileInstallationAsync(installationId, cancellationToken);
			var row = await targets.FindAsync(tenantId, userId, subscriptionId, cancellationToken);
			if (row != null && row.ConcurrencyStamp == stamp)
			{
				row.Disable();
				await subscriptions.UpdateAsync(row, cancellationToken: cancellationToken);
			}
			await write.CompleteAsync(cancellationToken);
		}
		return result.Outcome;
	}

	private DateTimeOffset Now() => new(clock.Now.ToUniversalTime());
	private static NotificationChannelSendResult Reject(string error) => new(NotificationProviderAcceptance.Rejected, null, error);
}
