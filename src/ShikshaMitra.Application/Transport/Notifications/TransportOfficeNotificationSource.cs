using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false), ExposeServices(typeof(INotificationSourceAdapter))]
public sealed class TransportOfficeNotificationSource(ICurrentTenant tenant,
	IRepository<TransportApplication, Guid> applications, IRepository<TransportRoute, Guid> routes, IRepository<TransportStop, Guid> stops, IRepository<TransportVehicle, Guid> vehicles,
	IRepository<FinanceAuditEvent, Guid> audits, IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportMember, Guid> members,
	TransportOfficeRecipients office, TransportNotificationEvidence evidence, IAsyncQueryableExecuter queries)
	: INotificationSourceAdapter, ITransientDependency
{
	public IReadOnlyCollection<string> EventKeys { get; } = [ReviewRequested, RouteCreated, RoutePublished, StopCreated, VehicleRegistered, FeeActionRequired];

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken token)
	{
		if (tenant.Id != context.TenantId || !EventKeys.Contains(context.EventKey) ||
			context.SourceType != SourceFor(context.EventKey) || context.SourceRevision != context.EventKey)
			return TransportNotificationEvidence.Unavailable(context);
		var tenantId = context.TenantId;
		var id = context.SourceId;
		var mediums = context.EventKey switch
		{
			ReviewRequested => (await applications.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
				x.Id == id && (x.Status == TransportApplicationStatus.Pending || x.Status == TransportApplicationStatus.Hold))
				.Select(x => (Guid?)x.AcademicMediumId),
			RouteCreated or RoutePublished => (await routes.GetQueryableAsync()).Where(x =>
				x.TenantId == tenantId && !x.IsDeleted && x.Id == id && (context.EventKey != RoutePublished || x.PublishedAt.HasValue))
				.Select(x => (Guid?)x.AcademicMediumId),
			StopCreated => (await stops.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Id == id)
				.Select(x => (Guid?)x.AcademicMediumId),
			VehicleRegistered => (await vehicles.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Id == id)
				.Select(x => (Guid?)x.AcademicMediumId),
			FeeActionRequired => await FeeReviewMediumAsync(tenantId, id),
			_ => throw new InvalidOperationException()
		};
		var mediumId = await queries.FirstOrDefaultAsync(mediums, token);
		if (!mediumId.HasValue) return TransportNotificationEvidence.Unavailable(context);
		var scope = await evidence.MediumScopeAsync(tenantId, mediumId.Value, token);
		if (scope == null) return TransportNotificationEvidence.Unavailable(context);
		var recipients = await office.ReadAsync(tenantId, scope, context.AffectedRecipients, token);
		return await evidence.SnapshotAsync(context, scope, recipients);
	}

	private async Task<IQueryable<Guid?>> FeeReviewMediumAsync(Guid tenantId, Guid id)
	{
		var entries = await audits.GetQueryableAsync();
		return from audit in entries
			join assignment in await assignments.GetQueryableAsync() on audit.EntityId equals assignment.Id
			join member in await members.GetQueryableAsync() on assignment.MemberId equals member.Id
			where audit.Id == id && audit.TenantId == tenantId && audit.Action == TransportStudentFeeSyncJob.ActionRequired &&
				assignment.TenantId == tenantId && !assignment.IsDeleted && member.TenantId == tenantId && !member.IsDeleted &&
				member.StudentId.HasValue && member.StudentId == audit.StudentId && member.AcademicMediumId == assignment.AcademicMediumId &&
				!entries.Any(x => x.TenantId == tenantId && x.Id == assignment.Id && x.Action == TransportStudentFeeSyncJob.Applied)
			select (Guid?)assignment.AcademicMediumId;
	}
}
