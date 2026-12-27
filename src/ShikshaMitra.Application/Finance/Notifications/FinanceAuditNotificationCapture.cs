using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Finance.Audit;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.Notifications;

public sealed class FinanceAuditNotificationCapture(ICurrentTenant tenant, IUnitOfWorkManager units,
	IRepository<NotificationRule, Guid> rules, IAsyncQueryableExecuter queries, IAbpLazyServiceProvider services) : ITransientDependency
{
	public async Task CaptureAsync(FinanceAuditEvent audit, CancellationToken cancellationToken = default)
	{
		if (tenant.Id is not Guid tenantId || audit.TenantId != tenantId || audit.AcademicYearId == null ||
			units.Current?.Options.IsTransactional != true) return;
		foreach (var item in FinanceAuditNotificationEvents.All.Where(x => x.EntityType == audit.EntityType && x.Action == audit.Action))
		{
			if (!item.StaffOnly && audit.StudentId == null) continue;
			if (!await queries.AnyAsync((await rules.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
				!x.IsDeleted && x.EventKey == item.Key && x.IsEnabled), cancellationToken)) continue;
			var occurredAt = new DateTimeOffset(audit.OccurredAt.ToUniversalTime());
			var writer = services.LazyGetRequiredService<INotificationIntentWriter>();
			await writer.WriteAsync(new(item.Key, FinanceAuditNotificationEvents.Source, audit.Id, item.Key, occurredAt,
				[], audit.ActorUserId, ExpiresAt: occurredAt.AddDays(3)), cancellationToken);
		}
	}
}
