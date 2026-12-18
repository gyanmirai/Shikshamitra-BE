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
public sealed class TransportStaffNotificationCapture(ICurrentTenant tenant, ICurrentUser current, IClock clock,
	IRepository<NotificationRule, Guid> rules, IAsyncQueryableExecuter queries, INotificationIntentWriter writer,
	TransportStaffNotificationSource sources) : ITransientDependency
{
	public Task CaptureAssignmentAsync(Guid id) => CaptureAsync(DriverAssigned, AssignmentSource, id);
	public Task CaptureMaintenanceAsync(Guid id) => CaptureAsync(MaintenanceRecorded, MaintenanceSource, id);

	private async Task CaptureAsync(string eventKey, string source, Guid id)
	{
		if (tenant.Id is not Guid tenantId || !await queries.AnyAsync((await rules.GetQueryableAsync()).Where(x =>
			x.TenantId == tenantId && !x.IsDeleted && x.EventKey == eventKey && x.IsEnabled)))
			return;
		var driver = await sources.GetDriverAsync(tenantId, eventKey, id, CancellationToken.None);
		if (driver == null) return;
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		await writer.WriteAsync(new(eventKey, source, id, eventKey, now,
			[driver.Recipient], current.Id, ExpiresAt: now.AddDays(3)), CancellationToken.None);
	}
}
