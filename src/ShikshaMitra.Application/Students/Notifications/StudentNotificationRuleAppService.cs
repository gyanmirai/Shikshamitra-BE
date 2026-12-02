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
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false), DisableAuditing]
public class StudentNotificationRuleAppService(StudentNotificationStaffAccess access, StudentNotificationCatalogue catalogue,
	AcademicNotificationRuleScopeAccess scopeAccess, NotificationEffectiveRuleResolver effectiveRules, IConfiguration settings,
	IRepository<NotificationRule, Guid> rules, NotificationRuleConfigurationCodec codec, AcademicNotificationRuleTemplates templates,
	INotificationPersonalWriteLock writeLock, StudentNotificationRulePairing pairing, StudentNotificationStaffAudit audit)
	: ApplicationService, IStudentNotificationRuleAppService
{
	public virtual async Task<StudentNotificationCatalogueDto> GetCatalogueAsync(CancellationToken cancellationToken = default)
	{
		var (tenantId, _, scope) = await access.RequireAsync(StudentNotificationStaffAccess.View, cancellationToken);
		var manual = new NotificationSourceAvailability(false, NotificationErrorCodes.SourceUnavailable);
		var events = catalogue.GetAll().Select(definition => new AcademicNotificationCatalogueEventDto(definition,
			catalogue.GetAvailability(definition.EventKey), manual)).ToArray();
		return new(events, [new(CommunicationChannelType.InApp, true)], scope.HasTenantWideScope())
		{
			IsQueueWorkerEnabled = NotificationQueueWorkerConfiguration.IsEnabled(settings),
			IsSchoolQueuePaused = NotificationQueueWorkerConfiguration.IsSchoolPaused(settings, tenantId),
			PausedChannels = NotificationQueueWorkerConfiguration.ReadPausedChannels(settings, tenantId)
				.Where(x => x == CommunicationChannelType.InApp).ToArray()
		};
	}

	public virtual async Task<PagedResultDto<AcademicNotificationRuleListItemDto>> GetRulesAsync(GetAcademicNotificationRulesDto input,
		CancellationToken cancellationToken = default)
	{
		var (tenantId, _, callerScope) = await access.RequireAsync(StudentNotificationStaffAccess.View, cancellationToken);
		var requested = new AcademicNotificationScopeDto(input.AcademicYearId, input.BoardId, input.MediumId, input.ClassId, input.DivisionId);
		var scope = await scopeAccess.RequireAsync(requested, tenantId, callerScope, cancellationToken);
		if (input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100)
			throw new BusinessException(NotificationErrorCodes.RuleConfigurationInvalid);
		var definitions = string.IsNullOrWhiteSpace(input.EventKey) ? catalogue.GetAll().ToArray() : [catalogue.Get(input.EventKey)];
		var page = definitions.OrderBy(x => x.EventKey, StringComparer.Ordinal).Skip(input.SkipCount).Take(input.MaxResultCount).ToArray();
		var matches = await effectiveRules.ResolveManyAsync(page.Select(x => x.EventKey).ToArray(), scope, cancellationToken);
		return new(definitions.Length, page.Select(definition =>
		{
			var row = matches.GetValueOrDefault(definition.EventKey);
			return new AcademicNotificationRuleListItemDto(definition.EventKey, requested,
				row == null ? null : Map(row, definition), row != null && row.ScopeKey != scope.Key);
		}).ToArray());
	}

	[UnitOfWork(true)]
	public virtual async Task<AcademicNotificationRuleDto> SaveRuleAsync(string eventKey, SaveAcademicNotificationRuleDto input,
		CancellationToken cancellationToken = default)
	{
		var (tenantId, actorId, callerScope) = await access.RequireAsync(StudentNotificationStaffAccess.Add, cancellationToken);
		var definition = catalogue.Get(eventKey);
		if (input.EventKey != definition.EventKey) throw new BusinessException(NotificationErrorCodes.EventUnknown);
		if (input.Enabled && !catalogue.GetAvailability(eventKey).IsAvailable)
			throw new BusinessException(NotificationErrorCodes.SourceUnavailable);
		var scope = await scopeAccess.RequireAsync(input.Scope, tenantId, callerScope, cancellationToken);
		var configuration = BuildConfiguration(input);
		var json = codec.Serialize(configuration, definition, allowNoTemplates: !input.Enabled);

		var lockKey = StudentNotificationRulePairing.AppliesTo(eventKey) ? "student-attendance-absence-rules" : $"student-rule:{eventKey}:{scope.Key}";
		await writeLock.AcquireAsync([lockKey], cancellationToken);
		var row = await AsyncExecuter.SingleOrDefaultAsync((await rules.GetQueryableAsync()).Where(x =>
			x.TenantId == tenantId && !x.IsDeleted && x.EventKey == eventKey && x.ScopeKey == scope.Key), cancellationToken);
		if (row == null ? !string.IsNullOrEmpty(input.ConcurrencyStamp) : row.ConcurrencyStamp != input.ConcurrencyStamp)
			throw new AbpDbConcurrencyException();
		await templates.EnsureAsync(tenantId, scope, definition, configuration, input.Enabled, cancellationToken);
		await pairing.EnsureAsync(tenantId, eventKey, scope, input.Enabled, cancellationToken);

		var isNew = row == null;
		row ??= new NotificationRule(GuidGenerator.Create(), tenantId, eventKey, scope);
		var previousRevision = row.Revision;
		row.Configure(input.Enabled, json, row.ConcurrencyStamp);
		if (isNew) await rules.InsertAsync(row, autoSave: true, cancellationToken: cancellationToken);
		else if (row.Revision != previousRevision) await rules.UpdateAsync(row, autoSave: true, cancellationToken: cancellationToken);
		if (isNew || row.Revision != previousRevision) await audit.WriteRuleAsync(tenantId, actorId, row, cancellationToken);
		return Map(row, definition);
	}

	private AcademicNotificationRuleDto Map(NotificationRule row, NotificationEventDefinition definition) =>
		new(row.Id, row.EventKey, new(row.AcademicYearId, row.BoardId, row.MediumId, row.ClassId, row.DivisionId),
			row.IsEnabled, row.Revision, row.ConcurrencyStamp,
			!row.IsEnabled && row.ConfigurationJson == "{}" ? null : codec.Deserialize(row.ConfigurationJson, definition, !row.IsEnabled));

	private static NotificationRuleRuntimeConfiguration BuildConfiguration(SaveAcademicNotificationRuleDto input)
	{
		var timing = input.Timing;
		var quiet = input.QuietHours;
		var defaults = StudentNotificationEventKeys.IsFixedStaffDue(input.EventKey)
			? NotificationRuleTimingConfiguration.Default with { ReminderSchoolDaysBefore = 0, QuietHoursEnabled = false }
			: NotificationRuleTimingConfiguration.Default;
		if (input.GuardianMode != NotificationGuardianMode.PrimaryOnly || timing == null || quiet == null ||
			timing.DelayMinutes != defaults.DelayMinutes || timing.ReminderSchoolDaysBefore != defaults.ReminderSchoolDaysBefore ||
			(timing.ReminderLocalTime ?? defaults.ReminderLocalTime) != defaults.ReminderLocalTime ||
			timing.ReviewerEscalationMinutes.HasValue || timing.ProgressMilestonePercentage.HasValue || timing.WeeklySummaryDay.HasValue ||
			quiet.Bypass || (quiet.Start ?? defaults.QuietStart) != defaults.QuietStart || (quiet.End ?? defaults.QuietEnd) != defaults.QuietEnd)
			throw new BusinessException(NotificationErrorCodes.RuleConfigurationInvalid);
		return new(1, input.GuardianMode, input.AdditionalGuardianRelationships, input.IncludeStudentAccount,
			input.StaffAudienceSelectors, input.Channels, input.TemplateIds, defaults with { QuietHoursEnabled = quiet.Enabled }, input.FallbackLanguage);
	}
}
