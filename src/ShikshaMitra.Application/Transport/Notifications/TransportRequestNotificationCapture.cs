using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Users;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false), DisableAuditing]
public sealed class TransportRequestNotificationCapture(ICurrentTenant tenant, ICurrentUser current, IClock clock,
	IRepository<NotificationRule, Guid> rules, IAsyncQueryableExecuter queries, INotificationIntentWriter writer) : ITransientDependency
{
	public async Task CaptureAsync(TransportApplication application, CancellationToken cancellationToken = default)
	{
		if (tenant.Id is not Guid tenantId || application.TenantId != tenantId ||
			application.MemberType != TransportMemberType.Student || application.StudentId is not Guid studentId)
			return;
		var eventKey = application.Status switch
		{
			TransportApplicationStatus.Pending => Submitted,
			TransportApplicationStatus.Approved => Approved,
			TransportApplicationStatus.Rejected => Rejected,
			TransportApplicationStatus.Hold => OnHold,
			TransportApplicationStatus.Cancelled => Cancelled,
			_ => null
		};
		if (eventKey == null) return;
		await CaptureEventAsync(eventKey, application, studentId, tenantId, cancellationToken);
		if (application.Status == TransportApplicationStatus.Approved && application.ApprovedAssignmentId.HasValue)
			await CaptureEventAsync(application.ApplicationType == TransportApplicationType.StopChange ? StopChanged : RouteAssigned,
				application, studentId, tenantId, cancellationToken);
	}

	private async Task CaptureEventAsync(string eventKey, TransportApplication application, Guid studentId, Guid tenantId,
		CancellationToken cancellationToken)
	{
		if (!await queries.AnyAsync((await rules.GetQueryableAsync()).Where(x =>
			x.TenantId == tenantId && !x.IsDeleted && x.EventKey == eventKey && x.IsEnabled), cancellationToken))
			return;
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		await writer.WriteAsync(new(eventKey, Source, application.Id, eventKey, now,
			[new("Student", studentId)], current.Id, ExpiresAt: now.AddDays(3)), cancellationToken);
	}
}
