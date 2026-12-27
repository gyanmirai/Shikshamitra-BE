using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Notification;

namespace ShikshaMitra.HR.Notifications;

[RemoteService(false), Authorize(Permission.View)]
public class HrNotificationSettingsAppService(HrNotificationAccess access, HrNotificationCatalogue catalogue,
	Lazy<HrNotificationDefaults> defaults, IRepository<NotificationRule, Guid> rules, NotificationRuleConfigurationCodec codec,
	Lazy<AcademicNotificationRuleTemplates> templates, NotificationEmailRoute emailRoute, Lazy<INotificationPersonalWriteLock> writeLock,
	IConfiguration configuration) : ApplicationService, IHrNotificationSettingsAppService
{
	private static readonly NotificationRuleScope School = NotificationRuleScope.Create();

	public virtual async Task<HrNotificationSettingsDto> GetAsync(CancellationToken cancellationToken) =>
		await ReadAsync(await access.RequireSchoolAsync(), cancellationToken);

	[UnitOfWork(true)]
	[Authorize(Permission.Add)]
	public virtual async Task<HrNotificationSettingsDto> SaveChangesAsync(SaveHrNotificationSettingsDto input,
		CancellationToken cancellationToken) => await ApplyAsync(input.Changes, cancellationToken);

	[UnitOfWork(true)]
	[Authorize(Permission.Add)]
	public virtual async Task<HrNotificationEventSettingDto> SaveAsync(string eventKey, SaveHrNotificationEventSettingDto input,
		CancellationToken cancellationToken)
	{
		var result = await ApplyAsync([new(eventKey, input.Enabled, input.EmailEnabled, input.ConcurrencyStamp)], cancellationToken);
		return result.Events.Single(x => x.EventKey == eventKey);
	}

	private async Task<HrNotificationSettingsDto> ApplyAsync(HrNotificationChangeDto[] changes, CancellationToken cancellationToken)
	{
		var tenantId = await access.RequireSchoolAsync();
		if (changes == null || changes.Length == 0 || changes.Length > catalogue.GetAll().Count ||
			changes.Any(x => x == null || string.IsNullOrWhiteSpace(x.EventKey) || x.EventKey.Length > 160 ||
				x.EmailEnabled && (!x.Enabled || !HrNotificationEventKeys.SupportsEmail(x.EventKey))) ||
			changes.DistinctBy(x => x.EventKey, StringComparer.Ordinal).Count() != changes.Length)
			throw new BusinessException(NotificationErrorCodes.RuleConfigurationInvalid);

		var definitions = changes.ToDictionary(x => x.EventKey, x => catalogue.Get(x.EventKey));
		var added = await defaults.Value.EnsureAsync(cancellationToken);
		// Overlapping batches and individual updates must take the same locks in the same order.
		foreach (var keys in definitions.Keys.Order(StringComparer.Ordinal).Select(key => $"hr-notification-rule:{key}").Chunk(4))
			await writeLock.Value.AcquireAsync(keys, cancellationToken);

		var saved = await LoadRulesAsync(tenantId, cancellationToken);
		var emailConfigured = await emailRoute.FindAsync(cancellationToken) != null;
		foreach (var change in changes)
		{
			// Missing after provisioning means this school deliberately removed the rule.
			if (!saved.TryGetValue(change.EventKey, out var rule)) throw new AbpDbConcurrencyException();
			var expected = added.Contains(change.EventKey) ? null : rule.ConcurrencyStamp;
			if ((expected ?? string.Empty) != (change.ConcurrencyStamp ?? string.Empty)) throw new AbpDbConcurrencyException();
			if (change.EmailEnabled && !emailConfigured && !HasEmail(definitions[change.EventKey], rule))
				throw new BusinessException(NotificationErrorCodes.RuleConfigurationInvalid);
		}

		var selections = changes.Select(change =>
		{
			var definition = definitions[change.EventKey];
			CommunicationChannelType[] channels = change.EmailEnabled
				? [CommunicationChannelType.InApp, CommunicationChannelType.Email] : [CommunicationChannelType.InApp];
			var settings = HrNotificationDefaults.Configuration(tenantId, definition, channels);
			return (definition, settings, change.Enabled);
		}).ToArray();
		await templates.Value.EnsureBatchAsync(tenantId, School, selections, cancellationToken);
		foreach (var (definition, settings, enabled) in selections)
		{
			var rule = saved[definition.EventKey];
			rule.Configure(enabled, codec.Serialize(settings, definition), rule.ConcurrencyStamp);
		}

		await CurrentUnitOfWork!.SaveChangesAsync(cancellationToken);
		return await ReadAsync(tenantId, cancellationToken, saved, emailConfigured);
	}

	private async Task<Dictionary<string, NotificationRule>> LoadRulesAsync(Guid tenantId, CancellationToken cancellationToken)
	{
		var keys = catalogue.GetAll().Select(x => x.EventKey).ToArray();
		var school = School.Key;
		return (await AsyncExecuter.ToListAsync((await rules.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
			!x.IsDeleted && x.ScopeKey == school && Enumerable.Contains(keys, x.EventKey)), cancellationToken)).ToDictionary(x => x.EventKey);
	}

	private async Task<HrNotificationSettingsDto> ReadAsync(Guid tenantId, CancellationToken cancellationToken,
		Dictionary<string, NotificationRule>? saved = null, bool? emailConfigured = null)
	{
		saved ??= await LoadRulesAsync(tenantId, cancellationToken);
		var definitions = catalogue.GetAll();
		// A worker may provision missing defaults between reads. Only an explicit deletion means removed.
		var deletedKeys = saved.Count == definitions.Count ? [] : await defaults.Value.FindKnownKeysAsync(removedOnly: true, cancellationToken);
		return new(definitions.Select(definition =>
		{
			var key = definition.EventKey;
			var rule = saved.GetValueOrDefault(key);
			var removed = rule == null && deletedKeys.Contains(key);
			var sample = HrNotificationContent.Sample(key);
			return new HrNotificationEventSettingDto(key, definition.Category, HrNotificationEventKeys.SupportsEmail(key),
				rule?.IsEnabled ?? !removed, rule != null && HasEmail(definition, rule), rule?.ConcurrencyStamp, removed,
				sample.Subject, sample.Message);
		}).ToArray(), NotificationQueueWorkerConfiguration.IsEnabled(configuration) &&
			!NotificationQueueWorkerConfiguration.IsSchoolPaused(configuration, tenantId),
			emailConfigured ?? await emailRoute.FindAsync(cancellationToken) != null);
	}

	private bool HasEmail(NotificationEventDefinition definition, NotificationRule rule) =>
		codec.Deserialize(rule.ConfigurationJson, definition, allowNoTemplates: !rule.IsEnabled)
			.Channels.Contains(CommunicationChannelType.Email);
}
