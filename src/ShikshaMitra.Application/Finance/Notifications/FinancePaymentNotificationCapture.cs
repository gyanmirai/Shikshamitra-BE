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
using static ShikshaMitra.Communication.Notifications.FinanceNotificationEventKeys;

namespace ShikshaMitra.Finance.Notifications;

[RemoteService(false), DisableAuditing]
public sealed class FinancePaymentNotificationCapture(ICurrentTenant tenant, ICurrentUser current, IClock clock,
	IRepository<NotificationRule, Guid> rules, IAsyncQueryableExecuter queries, INotificationIntentWriter writer) : ITransientDependency
{
	public async Task CaptureAsync(string eventKey, Guid transactionId, Guid? studentId, CancellationToken cancellationToken)
	{
		if (tenant.Id is not Guid tenantId || studentId is not Guid child || child == Guid.Empty ||
			!IsPaymentEvent(eventKey) || !await queries.AnyAsync((await rules.GetQueryableAsync())
				.Where(x => x.TenantId == tenantId && !x.IsDeleted && x.EventKey == eventKey && x.IsEnabled), cancellationToken))
			return;

		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		await writer.WriteAsync(new(eventKey, PaymentSource, transactionId, eventKey, now,
			[new("Student", child)], current.Id, ExpiresAt: now.AddDays(3)), cancellationToken);
	}
}
