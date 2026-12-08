using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Notification;

namespace ShikshaMitra.Finance.Notifications;

[RemoteService(false)]
public class FinanceNotificationRuleAppService(FinanceNotificationStaffAccess access, FinanceNotificationCatalogue catalogue,
	AcademicNotificationRuleScopeAccess scopeAccess, NotificationEffectiveRuleResolver effectiveRules,
	IRepository<NotificationRule, Guid> rules, NotificationRuleConfigurationCodec codec,
	AcademicNotificationRuleTemplates templates, INotificationPersonalWriteLock writeLock, IConfiguration settings,
	FinanceNotificationStaffDirectory staff)
	: ApplicationService, IFinanceNotificationRuleAppService
{
	public virtual async Task<StudentNotificationCatalogueDto> GetCatalogueAsync(CancellationToken cancellationToken)
	{
		var (tenantId, _, scope) = await access.RequireAsync(Permissions.View, cancellationToken);
		var events = catalogue.GetAll().Select(x => new AcademicNotificationCatalogueEventDto(x,
			new(true, null), new(false, NotificationErrorCodes.SourceUnavailable))).ToArray();
		return new(events, [new(CommunicationChannelType.InApp, true)], scope.HasTenantWideScope())
		{
			IsQueueWorkerEnabled = NotificationQueueWorkerConfiguration.IsEnabled(settings),
			IsSchoolQueuePaused = NotificationQueueWorkerConfiguration.IsSchoolPaused(settings, tenantId),
			PausedChannels = NotificationQueueWorkerConfiguration.ReadPausedChannels(settings, tenantId)
				.Where(x => x == CommunicationChannelType.InApp).ToArray()
		};
	}

	public virtual async Task<PagedResultDto<AcademicNotificationRuleListItemDto>> GetRulesAsync(
		GetAcademicNotificationRulesDto input, CancellationToken cancellationToken)
	{
		var (tenantId, _, caller) = await access.RequireAsync(Permissions.View, cancellationToken);
		var requested = new AcademicNotificationScopeDto(input.AcademicYearId, input.BoardId, input.MediumId, input.ClassId, input.DivisionId);
		var scope = await scopeAccess.RequireAsync(requested, tenantId, caller, cancellationToken);
		if (input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100)
			throw new BusinessException(NotificationErrorCodes.RuleConfigurationInvalid);
		var definitions = string.IsNullOrEmpty(input.EventKey) ? catalogue.GetAll().ToArray() : [catalogue.Get(input.EventKey)];
		var page = definitions.Skip(input.SkipCount).Take(input.MaxResultCount).ToArray();
		var matches = await effectiveRules.ResolveManyAsync(page.Select(x => x.EventKey).ToArray(), scope, cancellationToken);
		return new(definitions.Length, page.Select(definition =>
		{
			var rule = matches.GetValueOrDefault(definition.EventKey);
			return new AcademicNotificationRuleListItemDto(definition.EventKey, requested,
				rule == null ? null : Map(rule, definition), rule != null && rule.ScopeKey != scope.Key);
		}).ToArray());
	}

	[UnitOfWork(true)]
	public virtual async Task<AcademicNotificationRuleDto> SaveRuleAsync(string eventKey, SaveFinanceNotificationRuleDto input,
		CancellationToken cancellationToken)
	{
		var (tenantId, _, caller) = await access.RequireAsync(Permissions.Add, cancellationToken);
		var definition = catalogue.Get(eventKey);
		var scope = await scopeAccess.RequireAsync(input.Scope, tenantId, caller, cancellationToken);
		var staffEvent = FinanceAuditNotificationEvents.Find(eventKey) is { StaffOnly: true } item ? item : null;
		var ids = input.StaffUserIds ?? [];
		if (ids.Count > FinanceAuditNotificationEvents.MaxStaffRecipients || (staffEvent == null && ids.Count != 0))
			throw new BusinessException(NotificationErrorCodes.RuleConfigurationInvalid);
		if (staffEvent != null && ids.Count != 0 && input.Enabled)
			await staff.EnsureSelectionAsync(tenantId, staffEvent, ids, cancellationToken);
		var configuration = new NotificationRuleRuntimeConfiguration(1, NotificationGuardianMode.PrimaryOnly, [], false,
			staffEvent == null ? [] : [FinanceAuditNotificationEvents.SelectedStaff],
			[CommunicationChannelType.InApp], input.TemplateId is Guid id ? [id] : [],
			NotificationRuleTimingConfiguration.Default with { QuietHoursEnabled = false }, "en")
			{ FinanceStaffUserIds = staffEvent == null ? null : ids };
		var json = codec.Serialize(configuration, definition, allowNoTemplates: !input.Enabled);
		await writeLock.AcquireAsync([$"finance-notification-rule:{eventKey}:{scope.Key}"], cancellationToken);
		var row = await AsyncExecuter.SingleOrDefaultAsync((await rules.GetQueryableAsync()).Where(x =>
			x.TenantId == tenantId && !x.IsDeleted && x.EventKey == eventKey && x.ScopeKey == scope.Key), cancellationToken);
		if (row == null ? !string.IsNullOrEmpty(input.ConcurrencyStamp) : row.ConcurrencyStamp != input.ConcurrencyStamp)
			throw new AbpDbConcurrencyException();
		await templates.EnsureAsync(tenantId, scope, definition, configuration, input.Enabled, cancellationToken);

		var isNew = row == null;
		row ??= new NotificationRule(GuidGenerator.Create(), tenantId, eventKey, scope);
		var previous = row.Revision;
		row.Configure(input.Enabled, json, row.ConcurrencyStamp);
		if (isNew) await rules.InsertAsync(row, autoSave: true, cancellationToken: cancellationToken);
		else if (row.Revision != previous) await rules.UpdateAsync(row, autoSave: true, cancellationToken: cancellationToken);
		return Map(row, definition);
	}

	public virtual async Task<PagedResultDto<FinanceNotificationStaffOption>> GetStaffAsync(string eventKey, string? search,
		Guid[]? selected, int skipCount, CancellationToken cancellationToken)
	{
		var (tenantId, _, _) = await access.RequireAsync(Permissions.Add, cancellationToken);
		if (FinanceAuditNotificationEvents.Find(eventKey) is not { StaffOnly: true } item)
			throw new BusinessException(NotificationErrorCodes.EventUnknown);
		return await staff.ListAsync(tenantId, item, search, selected ?? [], skipCount, cancellationToken);
	}

	private AcademicNotificationRuleDto Map(NotificationRule row, NotificationEventDefinition definition) =>
		new(row.Id, row.EventKey, new(row.AcademicYearId, row.BoardId, row.MediumId, row.ClassId, row.DivisionId),
			row.IsEnabled, row.Revision, row.ConcurrencyStamp, codec.Deserialize(row.ConfigurationJson, definition, !row.IsEnabled));
}
