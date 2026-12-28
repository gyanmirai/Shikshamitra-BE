using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp;

namespace ShikshaMitra.Communication.Notifications;

public partial class NotificationTemplateRevisionService
{
	public virtual async Task<int> InitializeDefaultsAsync(string eventKey, CancellationToken cancellationToken = default)
	{
		var tenantId = RequireTenant();
		var definition = validator.GetDefinition(eventKey);
		await AuthorizeAsync(eventKey, null, NotificationTemplateAction.Write, cancellationToken);
		await writeLock.AcquireAsync([$"notification-template-defaults:{eventKey}"], cancellationToken);
		var variants = definition.RecipientSelectors.Select(x => x is "PrimaryGuardian" or "AdditionalGuardians" ? "Guardian" : x)
			.Distinct(StringComparer.Ordinal).SelectMany(kind => definition.SupportedChannels
				.Where(channel => channel != CommunicationChannelType.Sms).Select(channel => new {
				Kind = kind, Channel = channel, Id = DefaultTemplateId(tenantId, eventKey, kind, channel)
			})).ToArray();
		var ids = variants.Select(x => x.Id).ToArray();
		List<Guid> existing;
		using (filters.Disable<ISoftDelete>())
			existing = await executer.ToListAsync((await headers.GetQueryableAsync())
				.Where(x => x.TenantId == tenantId && Enumerable.Contains(ids, x.Id)).Select(x => x.Id), cancellationToken);
		var pending = new List<(CommunicationTemplate Header, CommunicationTemplateRevision Revision, string Name)>();
		foreach (var variant in variants.Where(x => !existing.Contains(x.Id)))
		{
			var content = defaults.Create(definition, variant.Kind, variant.Channel, "en");
			var header = new CommunicationTemplate(variant.Id, tenantId);
			var revision = new CommunicationTemplateRevision(DefaultId($"{variant.Id:N}:1"), tenantId, header.Id, 1,
				eventKey, variant.Kind, variant.Channel, "en", content.Subject, NormalizeBody(variant.Channel, content.Body), definition.SchemaVersion);
			Validate(revision);
			pending.Add((header, revision, $"{eventKey} / {variant.Kind} / {variant.Channel} / en"));
		}
		foreach (var (header, revision, name) in pending)
		{
			await headers.InsertAsync(header, autoSave: true, cancellationToken: cancellationToken);
			await revisions.InsertAsync(revision, autoSave: true, cancellationToken: cancellationToken);
			ApplyHeader(header, revision, name);
			await headers.UpdateAsync(header, autoSave: true, cancellationToken: cancellationToken);
		}
		return pending.Count;
	}

	/// <summary>
	/// Publishes the built-in wording for events that work without setup. The background worker calls it without a signed-in user,
	/// so the school comes from the current tenant. The caller holds the lock.
	/// </summary>
	internal async Task PublishDefaultsAsync(IReadOnlyCollection<NotificationEventDefinition> definitions, DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		var tenantId = tenant.Id ?? throw new BusinessException(NotificationErrorCodes.TenantRequired);
		var variants = definitions.SelectMany(definition => definition.RecipientSelectors.SelectMany(kind =>
			definition.SupportedChannels.Select(channel => (Definition: definition, Kind: kind, Channel: channel,
				Id: DefaultTemplateId(tenantId, definition.EventKey, kind, channel))))).ToArray();
		var ids = variants.Select(x => x.Id).ToArray();
		List<Guid> existing;
		using (filters.Disable<ISoftDelete>())
			existing = await executer.ToListAsync((await headers.GetQueryableAsync())
				.Where(x => x.TenantId == tenantId && Enumerable.Contains(ids, x.Id)).Select(x => x.Id), cancellationToken);
		var pending = new List<(CommunicationTemplate Header, CommunicationTemplateRevision Revision)>();
		foreach (var (definition, kind, channel, id) in variants.Where(x => !existing.Contains(x.Id)))
		{
			var content = defaults.Create(definition, kind, channel, "en");
			var revision = new CommunicationTemplateRevision(DefaultId($"{id:N}:1"), tenantId, id, 1, definition.EventKey, kind,
				channel, "en", content.Subject, NormalizeBody(channel, content.Body), definition.SchemaVersion);
			Validate(revision);
			revision.PublishDefault(now);
			pending.Add((new CommunicationTemplate(id, tenantId), revision));
		}
		if (pending.Count == 0) return;
		// The header points at its revision and the revision belongs to the header, so the header is completed last.
		await headers.InsertManyAsync(pending.Select(x => x.Header), autoSave: true, cancellationToken: cancellationToken);
		await revisions.InsertManyAsync(pending.Select(x => x.Revision), autoSave: true, cancellationToken: cancellationToken);
		foreach (var (header, revision) in pending)
		{
			ApplyHeader(header, revision, $"{revision.EventKey} / {revision.RecipientKind} / {revision.Channel} / en");
			header.ApprovalStatus = CommunicationTemplateApprovalStatus.Approved;
		}
		await headers.UpdateManyAsync(pending.Select(x => x.Header), autoSave: true, cancellationToken: cancellationToken);
	}

	internal static Guid DefaultTemplateId(Guid tenantId, string eventKey, string kind, CommunicationChannelType channel) =>
		DefaultId($"{tenantId:N}:{eventKey}:{kind}:{(int)channel}:en");

	// Stable IDs retain the deletion decision when defaults are initialized again.
	private static Guid DefaultId(string variant) => new(SHA256.HashData(Encoding.UTF8.GetBytes("ShikshaMitra.Notification.Default.v1:" + variant)).AsSpan(0, 16));
}
