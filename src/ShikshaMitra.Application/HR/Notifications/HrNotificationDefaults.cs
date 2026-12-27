using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Notifications;

/// <summary>
/// Gives each school in-app HR notifications without setup. It adds only what a school has never had,
/// so an event the school turned off, edited or removed keeps that choice.
/// </summary>
[RemoteService(false), DisableAuditing]
public class HrNotificationDefaults(ICurrentTenant tenant, IUnitOfWorkManager units, IClock clock, HrNotificationCatalogue catalogue,
	IAbpLazyServiceProvider services, IRepository<NotificationRule, Guid> rules, NotificationRuleConfigurationCodec codec,
	INotificationPersonalWriteLock writeLock, IGuidGenerator guids, IDataFilter filters, IAsyncQueryableExecuter queries) : ITransientDependency
{
	public virtual async Task ProvisionAsync(CancellationToken cancellationToken)
	{
		using (var check = units.Begin(requiresNew: true, isTransactional: false))
		{
			var missing = await FindMissingAsync(cancellationToken);
			await check.CompleteAsync(cancellationToken);
			if (missing.Count == 0) return;
		}
		using var unit = units.Begin(requiresNew: true, isTransactional: true);
		await EnsureAsync(cancellationToken);
		await unit.CompleteAsync(cancellationToken);
	}

	/// <summary>Adds missing defaults in the current transaction and returns the events it added.</summary>
	internal async Task<IReadOnlyCollection<string>> EnsureAsync(CancellationToken cancellationToken)
	{
		var tenantId = tenant.Id ?? throw new BusinessException(NotificationErrorCodes.TenantRequired);
		if ((await FindMissingAsync(cancellationToken)).Count == 0) return [];
		await writeLock.AcquireAsync(["hr-notification-defaults"], cancellationToken);
		var missing = await FindMissingAsync(cancellationToken);
		if (missing.Count == 0) return [];
		var templates = services.LazyGetRequiredService<NotificationTemplateRevisionService>();
		await templates.PublishDefaultsAsync(missing, new DateTimeOffset(clock.Now.ToUniversalTime()), cancellationToken);
		var added = missing.Select(definition =>
		{
			var rule = new NotificationRule(guids.Create(), tenantId, definition.EventKey, NotificationRuleScope.Create());
			rule.Configure(true, codec.Serialize(Configuration(tenantId, definition, [CommunicationChannelType.InApp]), definition), rule.ConcurrencyStamp);
			return rule;
		}).ToArray();
		await rules.InsertManyAsync(added, autoSave: true, cancellationToken: cancellationToken);
		return added.Select(x => x.EventKey).ToHashSet(StringComparer.Ordinal);
	}

	internal static NotificationRuleRuntimeConfiguration Configuration(Guid tenantId, NotificationEventDefinition definition,
		IReadOnlyList<CommunicationChannelType> channels) => new(1, NotificationGuardianMode.PrimaryOnly, [], false,
			definition.RecipientSelectors, channels, channels.SelectMany(channel => definition.RecipientSelectors.Select(kind =>
				NotificationTemplateRevisionService.DefaultTemplateId(tenantId, definition.EventKey, kind, channel))).ToArray(),
			NotificationRuleTimingConfiguration.Default with { QuietHoursEnabled = false }, "en");

	private async Task<List<NotificationEventDefinition>> FindMissingAsync(CancellationToken cancellationToken)
	{
		var known = await FindKnownKeysAsync(removedOnly: false, cancellationToken);
		return catalogue.GetAll().Where(x => !known.Contains(x.EventKey)).ToList();
	}

	internal async Task<List<string>> FindKnownKeysAsync(bool removedOnly, CancellationToken cancellationToken)
	{
		var tenantId = tenant.Id ?? throw new BusinessException(NotificationErrorCodes.TenantRequired);
		var keys = catalogue.GetAll().Select(x => x.EventKey).ToArray();
		var school = NotificationRuleScope.Create().Key;
		using (filters.Disable<ISoftDelete>())
			return await queries.ToListAsync((await rules.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
				x.ScopeKey == school && Enumerable.Contains(keys, x.EventKey) && (!removedOnly || x.IsDeleted))
				.Select(x => x.EventKey).Distinct(), cancellationToken);
	}
}
