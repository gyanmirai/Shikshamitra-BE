using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Finance.Notifications;

[ExposeServices(typeof(FinanceAuditNotificationSource))]
public sealed class FinanceAuditNotificationSource(ICurrentTenant tenant, ITenantStore tenants,
	IRepository<FinanceAuditEvent, Guid> audits, IRepository<StudentEnrollment, Guid> enrollments,
	IRepository<Standard, Guid> standards, IAsyncQueryableExecuter queries, FinanceNotificationCatalogue catalogue,
	NotificationEffectiveRuleResolver rules, NotificationRuleConfigurationCodec configurations,
	FinanceNotificationStaffDirectory staff) : INotificationSourceDefinition, ITransientDependency
{
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(FinanceAuditNotificationEvents.All.Select(x => x.Key).ToArray());
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		var unavailable = new NotificationSourceSnapshot(false, NotificationErrorCodes.SourceUnavailable, context.SourceRevision,
			null, new Dictionary<string, NotificationVariableValueDto>(), []);
		if (tenant.Id != context.TenantId || context.SourceType != FinanceAuditNotificationEvents.Source ||
			context.SourceRevision != context.EventKey || FinanceAuditNotificationEvents.Find(context.EventKey) is not { } item)
			return unavailable;
		var audit = await queries.FirstOrDefaultAsync((await audits.GetQueryableAsync()).Where(x => x.Id == context.SourceId &&
			x.TenantId == context.TenantId && x.EntityType == item.EntityType && x.Action == item.Action), cancellationToken);
		if (audit?.AcademicYearId is not Guid year || year == Guid.Empty || (!item.StaffOnly && !audit.StudentId.HasValue))
			return unavailable;
		var scope = await ScopeAsync(audit, context.TenantId, year, cancellationToken);
		var recipients = item.StaffOnly
			? await StaffAsync(scope, item, context.TenantId, cancellationToken)
			: [new NotificationRecipientRefDto("Student", audit.StudentId)];
		var school = tenant.Name ?? (await tenants.FindAsync(context.TenantId))?.Name;
		if (recipients.Count == 0 || string.IsNullOrWhiteSpace(school)) return unavailable;
		return new(true, null, context.SourceRevision, item.StaffOnly ? "/finance/dashboard" : "/dashboard?openNotifications=1",
			new Dictionary<string, NotificationVariableValueDto> { ["school_name"] = new(NotificationVariableType.Text, school) },
			recipients, AudienceSlices: [new(scope, recipients)]);
	}

	private async Task<IReadOnlyList<NotificationRecipientRefDto>> StaffAsync(
		NotificationSourceScopeDto scope, FinanceAuditNotificationEvent item, Guid tenantId, CancellationToken cancellationToken)
	{
		var rule = await rules.ResolveAsync(item.Key, NotificationRuleScope.Create(scope.AcademicYearId, scope.BoardId,
			scope.MediumId, scope.ClassId, scope.DivisionId), cancellationToken);
		if (rule is not { IsEnabled: true }) return [];
		NotificationRuleRuntimeConfiguration configuration;
		try
		{
			configuration = configurations.Deserialize(rule.ConfigurationJson, catalogue.Get(item.Key));
		}
		catch (BusinessException exception) when (exception.Code == NotificationErrorCodes.RuleConfigurationInvalid)
		{
			return [];
		}
		var ids = configuration.FinanceStaffUserIds?.ToArray() ?? [];
		return await staff.ReferencesAsync(tenantId, ids, cancellationToken);
	}

	private async Task<NotificationSourceScopeDto> ScopeAsync(FinanceAuditEvent audit, Guid tenantId, Guid year,
		CancellationToken cancellationToken)
	{
		if (audit.StudentId is not Guid student) return new(year);
		var placements = from enrollment in await enrollments.GetQueryableAsync()
			join standard in await standards.GetQueryableAsync() on enrollment.StandardId equals (Guid?)standard.Id
			where enrollment.TenantId == tenantId && !enrollment.IsDeleted && enrollment.IsActive &&
				enrollment.StudentId == student && enrollment.AcademicYearId == year && standard.TenantId == tenantId &&
				standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == year
			select new NotificationSourceScopeDto(year, standard.EducationMediumStage.EducationMedium.EducationBoardId,
				standard.EducationMediumStage.EducationMediumId, standard.Id, enrollment.DivisionId);
		var matches = await queries.ToListAsync(placements.Distinct().Take(2), cancellationToken);
		return matches.Count == 1 ? matches[0] : new(year);
	}
}
