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
	HrNotificationDefaults defaults, IRepository<NotificationRule, Guid> rules, NotificationRuleConfigurationCodec codec,
	AcademicNotificationRuleTemplates templates, NotificationEmailRoute emailRoute, INotificationPersonalWriteLock writeLock,
	IConfiguration configuration) : ApplicationService, IHrNotificationSettingsAppService
{
	private static readonly NotificationRuleScope School = NotificationRuleScope.Create();

	public virtual async Task<HrNotificationSettingsDto> GetAsync(CancellationToken cancellationToken)
	{
		var tenantId = await access.RequireSchoolAsync();
		var keys = catalogue.GetAll().Select(x => x.EventKey).ToArray();
		var school = School.Key;
		var saved = (await AsyncExecuter.ToListAsync((await rules.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
			!x.IsDeleted && x.ScopeKey == school && Enumerable.Contains(keys, x.EventKey)), cancellationToken)).ToDictionary(x => x.EventKey);
		return new(catalogue.GetAll().Select(definition => Map(definition, saved.GetValueOrDefault(definition.EventKey))).ToArray(),
			NotificationQueueWorkerConfiguration.IsEnabled(configuration) &&
				!NotificationQueueWorkerConfiguration.IsSchoolPaused(configuration, tenantId),
			await emailRoute.FindAsync(cancellationToken) != null);
	}

	[UnitOfWork(true)]
	[Authorize(Permission.Add)]
	public virtual async Task<HrNotificationEventSettingDto> SaveAsync(string eventKey, SaveHrNotificationEventSettingDto input,
		CancellationToken cancellationToken)
	{
		var tenantId = await access.RequireSchoolAsync();
		var definition = catalogue.Get(eventKey);
		if (input.EmailEnabled && !HrNotificationEventKeys.SupportsEmail(eventKey))
			throw new BusinessException(NotificationErrorCodes.RuleConfigurationInvalid);
		var added = await defaults.EnsureAsync(cancellationToken);
		await writeLock.AcquireAsync([$"hr-notification-rule:{eventKey}"], cancellationToken);
		var school = School.Key;
		var rule = await AsyncExecuter.SingleOrDefaultAsync((await rules.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
			!x.IsDeleted && x.EventKey == eventKey && x.ScopeKey == school), cancellationToken);
		// The defaults may have been stored by this very save, so the caller could not know their stamp.
		var expected = rule == null || added.Contains(eventKey) ? null : rule.ConcurrencyStamp;
		if ((expected ?? string.Empty) != (input.ConcurrencyStamp ?? string.Empty)) throw new AbpDbConcurrencyException();

		CommunicationChannelType[] channels = input.EmailEnabled
			? [CommunicationChannelType.InApp, CommunicationChannelType.Email] : [CommunicationChannelType.InApp];
		var settings = HrNotificationDefaults.Configuration(tenantId, definition, channels);
		await templates.EnsureAsync(tenantId, School, definition, settings, input.Enabled, cancellationToken);
		var isNew = rule == null;
		rule ??= new NotificationRule(GuidGenerator.Create(), tenantId, eventKey, School);
		var previous = rule.Revision;
		rule.Configure(input.Enabled, codec.Serialize(settings, definition), rule.ConcurrencyStamp);
		if (isNew) await rules.InsertAsync(rule, autoSave: true, cancellationToken: cancellationToken);
		else if (rule.Revision != previous) await rules.UpdateAsync(rule, autoSave: true, cancellationToken: cancellationToken);
		return Map(definition, rule);
	}

	// A school without a stored rule is about to receive the default, which is on and in-app only.
	private HrNotificationEventSettingDto Map(NotificationEventDefinition definition, NotificationRule? rule) =>
		new(definition.EventKey, definition.Category, HrNotificationEventKeys.SupportsEmail(definition.EventKey), rule?.IsEnabled ?? true,
			rule != null && codec.Deserialize(rule.ConfigurationJson, definition, allowNoTemplates: !rule.IsEnabled)
				.Channels.Contains(CommunicationChannelType.Email), rule?.ConcurrencyStamp);
}
