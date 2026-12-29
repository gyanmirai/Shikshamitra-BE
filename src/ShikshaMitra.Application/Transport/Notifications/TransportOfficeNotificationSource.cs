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

[RemoteService(false), ExposeServices(typeof(TransportOfficeNotificationSource))]
public sealed class TransportOfficeNotificationSource(ICurrentTenant tenant,
	IRepository<TransportApplication, Guid> applications, IRepository<TransportCancellationRequest, Guid> cancellations,
	IRepository<TransportRoute, Guid> routes, IRepository<TransportStop, Guid> stops, IRepository<TransportVehicle, Guid> vehicles,
	IRepository<FinanceAuditEvent, Guid> audits, IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportMember, Guid> members,
	TransportOfficeRecipients office, TransportNotificationEvidence evidence, IAsyncQueryableExecuter queries)
	: INotificationSourceDefinition, ITransientDependency
{
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { ReviewRequested, RouteCreated, RoutePublished, StopCreated, VehicleRegistered, FeeActionRequired });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken token)
	{
		if (tenant.Id != context.TenantId || !EventKeys.Contains(context.EventKey) ||
			context.SourceType != SourceFor(context.EventKey) || context.SourceRevision != context.EventKey)
			return TransportNotificationEvidence.Unavailable(context);
		var tenantId = context.TenantId;
		var id = context.SourceId;
		if (context.EventKey == CancellationReviewRequested)
		{
			var request = await queries.FirstOrDefaultAsync((await cancellations.GetQueryableAsync()).Where(row =>
				row.TenantId == tenantId && !row.IsDeleted && row.Id == id &&
				(row.Status == TransportApplicationStatus.Pending || row.Status == TransportApplicationStatus.Hold)), token);
			if (request == null) return TransportNotificationEvidence.Unavailable(context);
			var childScope = await evidence.StudentScopeAsync(tenantId, request.StudentId, request.AcademicMediumId, request.AcademicYearId, token);
			if (childScope == null) return TransportNotificationEvidence.Unavailable(context);
			var officeScope = new NotificationSourceScopeDto(childScope.AcademicYearId, childScope.BoardId, childScope.MediumId);
			var offices = await office.ReadAsync(tenantId, officeScope, context.AffectedRecipients, token);
			return await evidence.SnapshotAsync(context, officeScope, offices, relativeLink:
				$"/transport/application-management?view=cancellations&requestId={id:D}");
		}
		var scopes = context.EventKey switch
		{
			ReviewRequested => (await applications.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
				x.Id == id && (x.Status == TransportApplicationStatus.Pending || x.Status == TransportApplicationStatus.Hold))
				.Select(x => new ScopeKey(null, x.AcademicMediumId)),
			RouteCreated or RoutePublished => (await routes.GetQueryableAsync()).Where(x =>
				x.TenantId == tenantId && !x.IsDeleted && x.Id == id && (context.EventKey != RoutePublished || x.PublishedAt.HasValue))
				.Select(x => new ScopeKey(x.AcademicYearId, x.AcademicMediumId)),
			StopCreated => (await stops.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Id == id)
				.Select(x => new ScopeKey(x.AcademicYearId, x.AcademicMediumId)),
			VehicleRegistered => (await vehicles.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Id == id)
				.Select(x => new ScopeKey(x.AcademicYearId, x.AcademicMediumId)),
			FeeActionRequired => await FeeReviewScopeAsync(tenantId, id),
			_ => throw new InvalidOperationException()
		};
		var sourceScope = await queries.FirstOrDefaultAsync(scopes, token);
		if (sourceScope == null) return TransportNotificationEvidence.Unavailable(context);
		var scope = await evidence.OperationalScopeAsync(tenantId, sourceScope.YearId, sourceScope.MediumId, token);
		if (scope == null) return TransportNotificationEvidence.Unavailable(context);
		var recipients = await office.ReadAsync(tenantId, scope, context.AffectedRecipients, token);
		return await evidence.SnapshotAsync(context, scope, recipients);
	}

	private async Task<IQueryable<ScopeKey>> FeeReviewScopeAsync(Guid tenantId, Guid id)
	{
		var entries = await audits.GetQueryableAsync();
		return from audit in entries
			join assignment in await assignments.GetQueryableAsync() on audit.EntityId equals assignment.Id
			join member in await members.GetQueryableAsync() on assignment.MemberId equals member.Id
			where audit.Id == id && audit.TenantId == tenantId && audit.Action == TransportStudentFeeSyncJob.ActionRequired &&
				assignment.TenantId == tenantId && !assignment.IsDeleted && member.TenantId == tenantId && !member.IsDeleted &&
				member.StudentId.HasValue && member.StudentId == audit.StudentId && member.AcademicMediumId == assignment.AcademicMediumId &&
				!entries.Any(x => x.TenantId == tenantId && x.Id == assignment.Id && x.Action == TransportStudentFeeSyncJob.Applied)
			select new ScopeKey(null, assignment.AcademicMediumId);
	}

	private sealed record ScopeKey(Guid? YearId, Guid MediumId);
}
