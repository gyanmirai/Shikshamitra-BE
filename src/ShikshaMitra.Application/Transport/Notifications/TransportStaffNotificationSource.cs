using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false), ExposeServices(typeof(INotificationSourceAdapter), typeof(TransportStaffNotificationSource))]
public sealed class TransportStaffNotificationSource(ICurrentTenant tenant, ITenantStore tenants,
	IRepository<TransportRouteAssignment, Guid> assignments, IRepository<TransportVehicleMaintenanceRecord, Guid> maintenance,
	IRepository<TransportStaff, Guid> staff, IRepository<Employee, Guid> employees,
	IRepository<EducationMedium, Guid> mediums, IRepository<EducationBoard, Guid> boards, IAsyncQueryableExecuter queries)
	: INotificationSourceAdapter, ITransientDependency
{
	internal sealed record DriverEvidence(Guid UserId, Guid EmployeeId, Guid YearId, Guid BoardId, Guid MediumId)
	{
		internal NotificationRecipientRefDto Recipient => new(Driver, UserId: UserId, EmployeeId: EmployeeId);
		internal NotificationSourceScopeDto Scope => new(YearId, BoardId, MediumId);
	}

	public IReadOnlyCollection<string> EventKeys { get; } = [DriverAssigned, MaintenanceRecorded];

	internal async Task<DriverEvidence?> GetDriverAsync(Guid tenantId, string eventKey, Guid sourceId,
		CancellationToken cancellationToken)
	{
		if (tenant.Id != tenantId || !IsStaffEvent(eventKey)) return null;
		var current = (await assignments.GetQueryableAsync()).Where(x =>
			x.TenantId == tenantId && !x.IsDeleted && x.EffectiveTo == null);
		if (eventKey == DriverAssigned) current = current.Where(x => x.Id == sourceId);
		else
		{
			var records = (await maintenance.GetQueryableAsync()).Where(x =>
				x.TenantId == tenantId && !x.IsDeleted && x.Id == sourceId);
			current = current.Where(assignment => records.Any(record =>
				record.VehicleId == assignment.VehicleId && record.AcademicMediumId == assignment.AcademicMediumId));
		}

		var query = from assignment in current
			join driver in await staff.GetQueryableAsync() on assignment.DriverStaffId equals driver.Id
			join employee in await employees.GetQueryableAsync() on driver.EmployeeId equals employee.Id
			join medium in await mediums.GetQueryableAsync() on assignment.AcademicMediumId equals medium.Id
			join board in await boards.GetQueryableAsync() on medium.EducationBoardId equals board.Id
			where driver.TenantId == tenantId && !driver.IsDeleted && driver.Status == TransportStaffStatus.Active &&
				driver.Role == TransportStaffRole.Driver && driver.AcademicMediumId == assignment.AcademicMediumId &&
				employee.TenantId == tenantId && !employee.IsDeleted && employee.UserId.HasValue && employee.UserId != Guid.Empty &&
				employee.EmployeeStatusType == EmployeeStatusType.Active &&
				medium.TenantId == tenantId && !medium.IsDeleted && board.TenantId == tenantId && !board.IsDeleted
			select new DriverEvidence(employee.UserId!.Value, employee.Id, board.AcademicYearId, board.Id, medium.Id);
		var matches = await queries.ToListAsync(query.Distinct().Take(2), cancellationToken);
		return matches.Count == 1 ? matches[0] : null;
	}

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		var expectedSource = context.EventKey == DriverAssigned ? AssignmentSource : MaintenanceSource;
		if (tenant.Id != context.TenantId || !IsStaffEvent(context.EventKey) ||
			context.SourceType != expectedSource || context.SourceRevision != context.EventKey ||
			context.AffectedRecipients.Count != 1)
			return Unavailable(context);
		var evidence = await GetDriverAsync(context.TenantId, context.EventKey, context.SourceId, cancellationToken);
		if (evidence == null || evidence.Recipient != context.AffectedRecipients[0]) return Unavailable(context);
		var school = tenant.Name ?? (await tenants.FindAsync(context.TenantId))?.Name;
		if (string.IsNullOrWhiteSpace(school)) return Unavailable(context);
		return new(true, null, context.SourceRevision, "/dashboard?openNotifications=1",
			new Dictionary<string, NotificationVariableValueDto> { ["school_name"] = new(NotificationVariableType.Text, school) },
			[evidence.Recipient], AudienceSlices: [new(evidence.Scope, [evidence.Recipient])]);
	}

	private static NotificationSourceSnapshot Unavailable(NotificationIntentContext context) =>
		new(false, NotificationErrorCodes.SourceUnavailable, context.SourceRevision, null,
			new Dictionary<string, NotificationVariableValueDto>(), []);
}
