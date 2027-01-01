using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;

namespace ShikshaMitra.Communication.Notifications;

public sealed class MobilePushDispatchFanout(FcmConfiguration configuration, IAsyncQueryableExecuter queries,
	IRepository<MobilePushSubscription, Guid> subscriptions, IRepository<NotificationDispatch, Guid> dispatches,
	IRepository<CommunicationRecipientSnapshot, Guid> evidence, NotificationDispatchPayloadProtector protector,
	IGuidGenerator guids) : ITransientDependency
{
	internal async Task EnqueueAsync(Guid tenantId, NotificationIntent intent, NotificationDispatch original,
		NotificationInboxItem inbox, DateTimeOffset now, CancellationToken cancellationToken)
	{
		if (intent.SourceType == NotificationCampaignTypes.AcademicTemplateTestSource ||
			configuration.Read(tenantId, inbox.UserId, intent.EventKey) == null) return;
		var targets = await queries.ToListAsync((await subscriptions.GetQueryableAsync()).Where(x =>
			x.TenantId == tenantId && x.UserId == inbox.UserId && x.IsEnabled && !x.IsDeleted).Select(x => x.Id), cancellationToken);
		if (targets.Count == 0) return;
		var payload = protector.Unprotect(original);
		foreach (var subscriptionId in targets)
		{
			var id = guids.Create();
			var destination = subscriptionId.ToString("N");
			var deduplicationKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"mobile-push/{original.Id:N}/{destination}")));
			var key = new NotificationDispatchPayloadKey(tenantId, id, intent.Id, original.TemplateRevisionId,
				CommunicationChannelType.MobilePush, original.ContentHash);
			var protectedPayload = protector.Protect(key, payload with { Destination = destination, InboxItemId = inbox.Id });
			var row = new NotificationDispatch(id, tenantId, intent.Id, original.TemplateRevisionId, original.RecipientReferenceJson,
				original.RecipientContextKey, CommunicationChannelType.MobilePush, deduplicationKey, protectedPayload,
				original.ContentHash, deduplicationKey, now, original.ExpiresAt);
			var snapshot = new CommunicationRecipientSnapshot(guids.Create(), tenantId) {
				CampaignId = original.CampaignId!.Value, RecipientId = payload.Recipient.StudentId ?? payload.Recipient.EmployeeId ?? inbox.UserId,
				UserId = inbox.UserId, RecipientType = payload.Recipient.Kind, DisplayName = payload.Recipient.Kind,
				PreferredLanguageCode = payload.LanguageCode, IsEligible = true,
				ChannelEligibilityJson = NotificationRuntimeJson.Serialize(new { SchemaVersion = 1, IntentId = intent.Id,
					payload.SourceRecipient, payload.Recipient, Channel = CommunicationChannelType.MobilePush, ExclusionCode = (string?)null },
					NotificationErrorCodes.RuntimeSnapshotInvalid)
			};
			await evidence.InsertAsync(snapshot, cancellationToken: cancellationToken);
			row.BindPlanningEvidence(original.CampaignId.Value, snapshot.Id, null);
			await dispatches.InsertAsync(row, cancellationToken: cancellationToken);
		}
	}
}
