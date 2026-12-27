using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.StudentNotificationEventKeys;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false), DisableAuditing, ExposeServices(typeof(StudentLifecycleNotificationSource))]
public sealed class StudentLifecycleNotificationSource(ICurrentTenant tenant, ITenantStore tenants,
	StudentLifecycleNotificationRecords records, StudentLifecycleNotificationAudience audience) : INotificationSourceDefinition, ITransientDependency
{
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { ParentRegistrationReadyForReview, OnboardingCaseReady, OnboardingLoginDeliveryFailed });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken token)
	{
		if (context.TenantId == Guid.Empty || context.TenantId != tenant.Id ||
			StudentLifecycleNotificationRecords.SourceFor(context.EventKey) != context.SourceType) return Unavailable();
		var record = await records.ReadAsync(context.TenantId, context.SourceType, context.SourceId, token);
		if (record == null || record.Revision != context.SourceRevision) return Unavailable();
		var school = tenant.Name ?? (await tenants.FindAsync(context.TenantId))?.Name;
		if (string.IsNullOrWhiteSpace(school)) return Unavailable();
		var recipients = await audience.FindAsync(context, record.TargetId, token);
		return new(true, null, record.Revision, StudentLifecycleNotificationRecords.LinkFor(context.SourceType, record.TargetId),
			new Dictionary<string, NotificationVariableValueDto> { ["school_name"] = new(NotificationVariableType.Text, school) },
			recipients, AudienceSlices: [new(record.Scope, recipients)]);
	}

	private static NotificationSourceSnapshot Unavailable() =>
		new(false, NotificationErrorCodes.SourceUnavailable, string.Empty, null, new Dictionary<string, NotificationVariableValueDto>(), []);
}
