using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Repositories;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false)]
public class TransportNotificationHistoryAppService(TransportNotificationAccess access,
	TransportNotificationCatalogue catalogue, IPermissionChecker permissions, IStudentRepository students,
	IRepository<TransportApplication, Guid> applications, IRepository<TransportCancellationRequest, Guid> cancellations,
	IRepository<TransportRouteAssignment, Guid> assignments,
	IRepository<TransportVehicleMaintenanceRecord, Guid> maintenance, IRepository<TransportMember, Guid> members,
	IRepository<TransportRoute, Guid> routes, IRepository<TransportStop, Guid> stops,
	IRepository<TransportStaff, Guid> staff,
	IRepository<TransportVehicle, Guid> vehicles, IRepository<TransportVehicleCompliance, Guid> compliance,
	IRepository<TransportAttendanceRun, Guid> attendance, IRepository<FinanceAuditEvent, Guid> feeAudits,
	IRepository<EducationBoard, Guid> boards,
	IRepository<EducationMedium, Guid> mediums, IRepository<CommunicationCampaign, Guid> campaigns,
	IRepository<NotificationIntent, Guid> intents,
	IRepository<NotificationDispatch, Guid> dispatches, TransportAttendanceRosterAccess rosterAccess) : ApplicationService, ITransportNotificationHistoryAppService
{
	public virtual async Task<PagedResultDto<TransportNotificationHistoryItemDto>> GetHistoryAsync(
		TransportNotificationHistoryQuery input, CancellationToken cancellationToken)
	{
		var (tenantId, actorId, scope) = await access.RequireAsync(Permissions.Notification.View, cancellationToken);
		if (input.AcademicYearId == Guid.Empty || input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100 ||
			input.From > input.To || input.Status.HasValue && !Enum.IsDefined(input.Status.Value))
			throw new BusinessException(NotificationErrorCodes.RuleConfigurationInvalid);
		if (!string.IsNullOrEmpty(input.EventKey)) _ = catalogue.Get(input.EventKey);
		var canReadRequests = await permissions.IsGrantedAsync(Permissions.ApplicationManagement.View);
		var canReadRoutes = await permissions.IsGrantedAsync(Permissions.RouteManagement.View);
		var canReadVehicles = await permissions.IsGrantedAsync(Permissions.VehicleManagement.View);
		var canReadStops = await permissions.IsGrantedAsync(Permissions.StopManagement.View);
		var canReadStaff = await permissions.IsGrantedAsync(Permissions.TransportStaffManagement.View);
		var canReadAttendance = await permissions.IsGrantedAsync(Permissions.Attendance.View);
		if (!canReadRequests && !canReadRoutes && !canReadVehicles && !canReadStops && !canReadStaff && !canReadAttendance) return new(0, []);

		var children = StudentScopeAccessService.ApplyScope((await students.GetQueryableWithoutAutoIncludesAsync()).Where(x =>
			x.TenantId == tenantId && !x.IsDeleted && x.AcademicYearId == input.AcademicYearId), scope);
		var visibleRequests = from request in await applications.GetQueryableAsync()
			join student in children on request.StudentId equals (Guid?)student.Id
			where request.TenantId == tenantId && !request.IsDeleted && request.AcademicMediumId == student.AcademicMediumId
			select request.Id;
		var visibleCancellations = from request in await cancellations.GetQueryableAsync()
			join student in children on request.StudentId equals student.Id
			where request.TenantId == tenantId && !request.IsDeleted && request.AcademicYearId == input.AcademicYearId &&
				request.AcademicMediumId == student.AcademicMediumId
			select request.Id;
		visibleRequests = visibleRequests.Union(visibleCancellations);
		var visibleMediums = from medium in await mediums.GetQueryableAsync()
			join board in await boards.GetQueryableAsync() on medium.EducationBoardId equals board.Id
			where medium.TenantId == tenantId && !medium.IsDeleted && board.TenantId == tenantId && !board.IsDeleted &&
				board.AcademicYearId == input.AcademicYearId
			select new { MediumId = medium.Id, BoardId = board.Id, board.AcademicYearId };
		if (!scope.HasTenantWideScope())
			visibleMediums = visibleMediums.Where(x => scope.WildcardBoardAcademicYearIds.Contains(x.AcademicYearId) ||
				scope.WildcardMediumBoardIds.Contains(x.BoardId) || scope.WildcardMediumStageMediumIds.Contains(x.MediumId));
		var mediumIds = visibleMediums.Select(x => x.MediumId);
		var yearWide = scope.HasAcademicYearWideScope(input.AcademicYearId);
		var attendanceOffice = canReadAttendance && yearWide &&
			(await rosterAccess.ResolveAsync(tenantId, actorId, input.AcademicYearId)).IsOffice;
		var routeAssignments = (await assignments.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
			!x.IsDeleted && (x.AcademicYearId.HasValue ? yearWide && x.AcademicYearId == input.AcademicYearId :
			 mediumIds.Contains(x.AcademicMediumId))).Select(x => x.Id);
		var maintenanceRecords = (await maintenance.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
			!x.IsDeleted && (x.AcademicYearId.HasValue ? yearWide && x.AcademicYearId == input.AcademicYearId :
			 mediumIds.Contains(x.AcademicMediumId))).Select(x => x.Id);
		var visibleReviewRequests = (await applications.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			mediumIds.Contains(x.AcademicMediumId)).Select(x => x.Id);
		visibleReviewRequests = visibleReviewRequests.Union((await cancellations.GetQueryableAsync()).Where(x =>
			x.TenantId == tenantId && !x.IsDeleted && x.AcademicYearId == input.AcademicYearId &&
			(yearWide || mediumIds.Contains(x.AcademicMediumId))).Select(x => x.Id));
		var visibleMembers = from member in await members.GetQueryableAsync()
			join student in children on member.StudentId equals (Guid?)student.Id
			where member.TenantId == tenantId && !member.IsDeleted && member.AcademicMediumId == student.AcademicMediumId
			select member.Id;
		var visibleRoutes = (await routes.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			(x.AcademicYearId.HasValue ? yearWide && x.AcademicYearId == input.AcademicYearId :
			 mediumIds.Contains(x.AcademicMediumId))).Select(x => x.Id);
		var visibleStops = (await stops.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			(x.AcademicYearId.HasValue ? yearWide && x.AcademicYearId == input.AcademicYearId :
			 mediumIds.Contains(x.AcademicMediumId))).Select(x => x.Id);
		var visibleStaff = (await staff.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			(x.AcademicYearId.HasValue ? yearWide && x.AcademicYearId == input.AcademicYearId :
			 mediumIds.Contains(x.AcademicMediumId))).Select(x => x.Id);
		var visibleVehicles = (await vehicles.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			(x.AcademicYearId.HasValue ? yearWide && x.AcademicYearId == input.AcademicYearId :
			 mediumIds.Contains(x.AcademicMediumId))).Select(x => x.Id);
		var visibleCompliance = (await compliance.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			visibleVehicles.Contains(x.VehicleId) && (x.AcademicYearId.HasValue ? yearWide && x.AcademicYearId == input.AcademicYearId :
			 mediumIds.Contains(x.AcademicMediumId))).Select(x => x.Id);
		var visibleAttendance = (await attendance.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
			x.AcademicYearId == input.AcademicYearId && (attendanceOffice || mediumIds.Contains(x.AcademicMediumId))).Select(x => x.Id);
		var visibleFees = from audit in await feeAudits.GetQueryableAsync()
			join student in children on audit.StudentId equals (Guid?)student.Id
			where audit.TenantId == tenantId && audit.AcademicYearId == input.AcademicYearId
			select audit.Id;
		var work = from intent in await intents.GetQueryableAsync()
			join campaign in await campaigns.GetQueryableAsync() on intent.CampaignId equals (Guid?)campaign.Id
			where intent.TenantId == tenantId && !intent.IsDeleted && campaign.TenantId == tenantId && !campaign.IsDeleted &&
				campaign.CampaignType == NotificationCampaignTypes.Transport && campaign.SourceModule == CommunicationSourceModule.Transport &&
				((canReadRequests && intent.SourceType == TransportNotificationEventKeys.Source && visibleRequests.Contains(intent.SourceId)) ||
				 (canReadRoutes && intent.SourceType == TransportNotificationEventKeys.AssignmentSource && routeAssignments.Contains(intent.SourceId)) ||
				 (canReadVehicles && intent.SourceType == TransportNotificationEventKeys.MaintenanceSource && maintenanceRecords.Contains(intent.SourceId)) ||
				 (canReadRequests && intent.SourceType == TransportNotificationEventKeys.RequestReviewSource && visibleReviewRequests.Contains(intent.SourceId)) ||
				 (canReadRequests && intent.SourceType == TransportNotificationEventKeys.MemberSource && visibleMembers.Contains(intent.SourceId)) ||
				 (canReadRequests && (intent.SourceType == TransportNotificationEventKeys.FeeSource || intent.SourceType == TransportNotificationEventKeys.FeeReviewSource) && visibleFees.Contains(intent.SourceId)) ||
				 (canReadRoutes && intent.SourceType == TransportNotificationEventKeys.RouteSource && visibleRoutes.Contains(intent.SourceId)) ||
				 (canReadRoutes && intent.SourceType == TransportNotificationEventKeys.RouteStopSource && visibleRoutes.Contains(intent.SourceId)) ||
				 (canReadStops && intent.SourceType == TransportNotificationEventKeys.StopSource && visibleStops.Contains(intent.SourceId)) ||
				 (canReadStaff && intent.SourceType == TransportNotificationEventKeys.StaffSource && visibleStaff.Contains(intent.SourceId)) ||
				 (canReadVehicles && intent.SourceType == TransportNotificationEventKeys.VehicleSource && visibleVehicles.Contains(intent.SourceId)) ||
				 (canReadVehicles && intent.SourceType == TransportNotificationEventKeys.ComplianceSource && visibleCompliance.Contains(intent.SourceId)) ||
				 (canReadAttendance && intent.SourceType == TransportNotificationEventKeys.AttendanceSource && visibleAttendance.Contains(intent.SourceId)))
			select intent;
		if (!string.IsNullOrEmpty(input.EventKey)) work = work.Where(x => x.EventKey == input.EventKey);
		if (input.From is { } from) work = work.Where(x => x.OccurredAt >= from);
		if (input.To is { } to) work = work.Where(x => x.OccurredAt < to);

		var attempts = (await dispatches.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted);
		var history = from intent in work
			join attempt in attempts on intent.Id equals attempt.IntentId into deliveries
			from attempt in deliveries.DefaultIfEmpty()
			where !input.Status.HasValue || attempt != null && attempt.Status == input.Status.Value
			orderby intent.OccurredAt descending, intent.Id descending, attempt.Id descending
			select new TransportNotificationHistoryItemDto(intent.CampaignId!.Value, intent.EventKey, intent.OccurredAt,
				intent.Status, attempt == null ? null : attempt.Status, attempt == null ? null : attempt.AttemptNumber,
				attempt == null ? intent.ErrorCode : attempt.ErrorCode ?? intent.ErrorCode);
		return new(await AsyncExecuter.LongCountAsync(history, cancellationToken),
			await AsyncExecuter.ToListAsync(history.Skip(input.SkipCount).Take(input.MaxResultCount), cancellationToken));
	}
}
