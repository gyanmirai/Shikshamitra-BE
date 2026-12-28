using System;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Users;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false), DisableAuditing]
public sealed class TransportCancellationNotificationCapture(ICurrentTenant tenant, ICurrentUser current, IClock clock,
	TransportNotificationEvidence evidence, NotificationEffectiveRuleResolver rules, INotificationIntentWriter writer) : ITransientDependency
{
	// A configured rule also suppresses the direct notice when explicitly disabled. With no
	// applicable rule, the request discussion retains its existing opposite-party notice.
	internal async Task<bool> CaptureAsync(TransportCancellationRequest request, string eventKey, CancellationToken token = default)
	{
		if (tenant.Id is not Guid tenantId || request.TenantId != tenantId) return false;
		var scope = await evidence.StudentScopeAsync(tenantId, request.StudentId, request.AcademicMediumId, request.AcademicYearId, token);
		if (scope == null) return false;
		var office = eventKey == CancellationReviewRequested;
		var ruleScope = NotificationRuleScope.Create(scope.AcademicYearId, scope.BoardId, scope.MediumId,
			office ? null : scope.ClassId, office ? null : scope.DivisionId);
		var rule = await rules.ResolveAsync(eventKey, ruleScope, token);
		if (rule == null) return false;
		if (rule.IsEnabled)
		{
			var now = new DateTimeOffset(clock.Now.ToUniversalTime());
			await writer.WriteAsync(new(eventKey, SourceFor(eventKey)!, request.Id, eventKey, now,
				office ? [] : [new("Student", request.StudentId)], current.Id, ExpiresAt: now.AddDays(3)), token);
		}
		return true;
	}
}
