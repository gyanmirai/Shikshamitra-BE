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

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false), DisableAuditing]
public sealed class StudentLifecycleNotificationCapture(ICurrentTenant tenant, ICurrentUser current, IClock clock,
	IRepository<NotificationRule, Guid> rules, IAsyncQueryableExecuter queries, StudentLifecycleNotificationRecords records,
	INotificationIntentWriter writer) : ITransientDependency
{
	public async Task CaptureAsync(string eventKey, Guid sourceId, CancellationToken cancellationToken = default)
	{
		if (tenant.Id is not Guid tenantId || StudentLifecycleNotificationRecords.SourceFor(eventKey) is not { } sourceType ||
			!await queries.AnyAsync((await rules.GetQueryableAsync()).Where(rule => rule.TenantId == tenantId && !rule.IsDeleted &&
				rule.EventKey == eventKey && rule.IsEnabled), cancellationToken)) return;

		var record = await records.ReadAsync(tenantId, sourceType, sourceId, cancellationToken);
		if (record == null) return;
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		await writer.WriteAsync(new(eventKey, sourceType, sourceId, record.Revision, now, [], current.Id, ExpiresAt: now.AddDays(3)), cancellationToken);
	}
}
