using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false), ExposeServices(typeof(TransportStaffNotificationSource))]
public sealed class TransportStaffNotificationSource(ICurrentTenant tenant,
	IRepository<TransportRouteAssignment, Guid> assignments, IRepository<TransportVehicleMaintenanceRecord, Guid> maintenance,
	IRepository<TransportRouteStop, Guid> routeStops, IRepository<TransportStaff, Guid> staff,
	IRepository<Employee, Guid> employees, TransportNotificationEvidence evidence, IAsyncQueryableExecuter queries)
	: INotificationSourceDefinition, ITransientDependency
{
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { DriverAssigned, ConductorAssigned, MaintenanceRecorded, StaffAdded, RouteStopAdded });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken token)
	{
		if (tenant.Id != context.TenantId || !EventKeys.Contains(context.EventKey) ||
			context.SourceType != SourceFor(context.EventKey))
			return TransportNotificationEvidence.Unavailable(context);

		Guid routeStopId = Guid.Empty;
		if (context.EventKey == RouteStopAdded)
		{
			var prefix = RouteStopAdded + ":";
			if (!context.SourceRevision.StartsWith(prefix, StringComparison.Ordinal) ||
				!Guid.TryParseExact(context.SourceRevision[prefix.Length..], "N", out routeStopId))
				return TransportNotificationEvidence.Unavailable(context);
		}
		else if (context.SourceRevision != context.EventKey) return TransportNotificationEvidence.Unavailable(context);

		var tenantId = context.TenantId;
		var kind = StaffSelector(context.EventKey)!;
		var selected = (await staff.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			x.Status == TransportStaffStatus.Active);
		if (context.EventKey == StaffAdded)
			selected = selected.Where(x => x.Id == context.SourceId);
		else
		{
			var current = (await assignments.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted && x.EffectiveTo == null);
			if (context.EventKey is DriverAssigned or ConductorAssigned)
				current = current.Where(x => x.Id == context.SourceId);
			else if (context.EventKey == MaintenanceRecorded)
			{
				var records = (await maintenance.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Id == context.SourceId);
				current = current.Where(assignment => records.Any(record => record.VehicleId == assignment.VehicleId &&
					(record.AcademicYearId.HasValue ? assignment.AcademicYearId == record.AcademicYearId :
					 !assignment.AcademicYearId.HasValue && record.AcademicMediumId == assignment.AcademicMediumId)));
			}
			else
			{
				var links = (await routeStops.GetQueryableAsync()).Where(x => x.Id == routeStopId && x.RouteId == context.SourceId && x.TenantId == tenantId && !x.IsDeleted);
				current = current.Where(assignment => links.Any(link => link.RouteId == assignment.RouteId));
			}
			var role = context.EventKey == ConductorAssigned ? TransportStaffRole.Conductor : TransportStaffRole.Driver;
			selected = selected.Where(x => x.Role == role && current.Any(a =>
				(role == TransportStaffRole.Conductor ? a.ConductorStaffId == x.Id : a.DriverStaffId == x.Id) &&
				(x.AcademicYearId.HasValue ? a.AcademicYearId == x.AcademicYearId :
				 !a.AcademicYearId.HasValue && a.AcademicMediumId == x.AcademicMediumId)));
		}

		var query = from person in selected
			join employee in await employees.GetQueryableAsync() on person.EmployeeId equals employee.Id
			where employee.TenantId == tenantId && !employee.IsDeleted && employee.UserId.HasValue &&
				employee.UserId != Guid.Empty && employee.EmployeeStatusType == EmployeeStatusType.Active
			select new { UserId = employee.UserId!.Value, EmployeeId = employee.Id, YearId = person.AcademicYearId, MediumId = person.AcademicMediumId };
		var matches = await queries.ToListAsync(query.Distinct().Take(2), token);
		if (matches.Count != 1) return TransportNotificationEvidence.Unavailable(context);
		var match = matches[0];
		var recipient = new NotificationRecipientRefDto(kind, UserId: match.UserId, EmployeeId: match.EmployeeId);
		if (context.AffectedRecipients.Count > 0 && (context.AffectedRecipients.Count != 1 || context.AffectedRecipients[0] != recipient))
			return TransportNotificationEvidence.Unavailable(context);
		var scope = await evidence.OperationalScopeAsync(tenantId, match.YearId, match.MediumId, token);
		return await evidence.SnapshotAsync(context, scope, [recipient]);
	}
}
