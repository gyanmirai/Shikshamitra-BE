using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Academic.Notifications;

[RemoteService(false)]
public sealed class AcademicNotificationRuleTemplates(IRepository<CommunicationTemplate, Guid> headers,
	IRepository<CommunicationTemplateRevision, Guid> revisions, IAsyncQueryableExecuter queries,
	NotificationTemplateSnapshotSelector snapshots) : ITransientDependency
{
	internal async Task EnsureAsync(Guid tenant, NotificationRuleScope scope, NotificationEventDefinition definition,
		NotificationRuleRuntimeConfiguration configuration, bool enabled, CancellationToken cancellationToken)
	{
		if (configuration.TemplateIds.Count == 0) return;
		var query = await GetMatchingRevisionsAsync(tenant, scope, definition, configuration, enabled, currentOnly: false);
		var ids = await queries.ToListAsync(query.Select(x => x.TemplateId).Distinct(), cancellationToken);
		if (ids.Count != configuration.TemplateIds.Count) throw new BusinessException(NotificationErrorCodes.TemplateInvalid);
		if (enabled) await snapshots.PinAsync(configuration, definition, cancellationToken);
	}

	// Check each rule against its own template IDs, even when two rules share a channel or recipient kind.
	internal async Task EnsureBatchAsync(Guid tenant, NotificationRuleScope scope,
		IReadOnlyList<(NotificationEventDefinition Definition, NotificationRuleRuntimeConfiguration Configuration, bool Enabled)> rules,
		CancellationToken cancellationToken)
	{
		var ids = rules.SelectMany(x => x.Configuration.TemplateIds).Distinct().ToArray();
		var query = await GetScopedRevisionsAsync(tenant, scope, ids, currentOnly: false);
		var rows = await queries.ToListAsync(query.Select(x => new
		{
			x.TemplateId, x.EventKey, x.SchemaVersion, x.RecipientKind, x.Channel, x.LanguageCode, x.IsPublished
		}), cancellationToken);
		var byEvent = rows.ToLookup(x => x.EventKey, StringComparer.Ordinal);
		foreach (var (definition, configuration, enabled) in rules)
		{
			var kinds = NotificationTemplateSnapshotSelector.RecipientKinds(configuration, definition);
			var matches = byEvent[definition.EventKey].Where(x => x.SchemaVersion == definition.SchemaVersion &&
				(!enabled || x.IsPublished) && configuration.TemplateIds.Contains(x.TemplateId) &&
				kinds.Contains(x.RecipientKind) && configuration.Channels.Contains(x.Channel)).ToArray();
			if (matches.Select(x => x.TemplateId).Distinct().Count() != configuration.TemplateIds.Count)
				throw new BusinessException(NotificationErrorCodes.TemplateInvalid);
			if (enabled) NotificationTemplateSnapshotSelector.EnsureCoverage(configuration, kinds,
				matches.Select(x => (x.RecipientKind, x.Channel, x.LanguageCode)).ToArray());
		}
	}

	internal async Task<IReadOnlyList<CommunicationTemplateRevision>> LoadSampleRevisionsAsync(Guid tenant,
		NotificationRuleScope scope, NotificationEventDefinition definition, NotificationRuleRuntimeConfiguration configuration,
		CancellationToken cancellationToken)
	{
		if (configuration.TemplateIds.Count == 0) return [];
		var query = await GetMatchingRevisionsAsync(tenant, scope, definition, configuration, publishedOnly: false, currentOnly: true);
		return await queries.ToListAsync(query.OrderBy(x => x.RecipientKind).ThenBy(x => x.Channel)
			.ThenBy(x => x.LanguageCode).ThenBy(x => x.Id), cancellationToken);
	}

	private async Task<IQueryable<CommunicationTemplateRevision>> GetMatchingRevisionsAsync(Guid tenant, NotificationRuleScope scope,
		NotificationEventDefinition definition, NotificationRuleRuntimeConfiguration configuration, bool publishedOnly, bool currentOnly)
	{
		var ids = configuration.TemplateIds.ToArray();
		var channels = configuration.Channels.ToArray();
		var kinds = NotificationTemplateSnapshotSelector.RecipientKinds(configuration, definition);
		var scoped = await GetScopedRevisionsAsync(tenant, scope, ids, currentOnly);
		return scoped.Where(revision => (!publishedOnly || revision.IsPublished) &&
			revision.EventKey == definition.EventKey && revision.SchemaVersion == definition.SchemaVersion &&
			Enumerable.Contains(kinds, revision.RecipientKind) && Enumerable.Contains(channels, revision.Channel));
	}

	private async Task<IQueryable<CommunicationTemplateRevision>> GetScopedRevisionsAsync(Guid tenant,
		NotificationRuleScope scope, Guid[] ids, bool currentOnly)
	{
		return from header in await headers.GetQueryableAsync()
			join revision in await revisions.GetQueryableAsync() on header.Id equals revision.TemplateId
			where header.TenantId == tenant && revision.TenantId == tenant && !header.IsDeleted &&
				!revision.IsDeleted && !revision.IsRetired && Enumerable.Contains(ids, header.Id) &&
				(!currentOnly || header.CurrentNotificationRevisionId == revision.Id) &&
				(header.AcademicMediumId == null || header.AcademicMediumId == scope.MediumId)
			select revision;
	}
}
