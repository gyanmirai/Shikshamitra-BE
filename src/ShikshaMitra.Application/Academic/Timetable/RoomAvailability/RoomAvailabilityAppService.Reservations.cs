using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Users;
using Volo.Abp.Data;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Timetable.RoomAvailability;

public partial class RoomAvailabilityAppService
{
    [UnitOfWork(true)]
    [Authorize(ManagePermission)]
    public Task<RoomReservationDto> CreateReservationAsync(CreateRoomReservationDto input) =>
        CreateReservationCoreAsync(input);

    private async Task<RoomReservationDto> CreateReservationCoreAsync(CreateRoomReservationDto input,
        IReadOnlyCollection<RoomConflictAcademicScope>? calendarScopes = null)
    {
        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>().AcquireAsync(CurrentTenant.Id,
            new[] { input.RoomId, input.TeacherId.GetValueOrDefault() });
        var dates = input.IsRecurring && input.RecurringConfig != null
            ? GenerateRecurringDates(input.Date, input.RecurringConfig) : new List<DateTime>();
        var mainWindow = new RoomConflictWindow(input.RoomId, input.Date, input.StartTime, input.EndTime,
            null, input.TeacherId, input.StandardId, input.DivisionId, input.AcademicMediumId);
        var series = input.IsRecurring && input.RecurringConfig != null
            ? await _conflictService.CreateSessionAsync(dates.Select(date => mainWindow with { Date = date }).Prepend(mainWindow).ToList())
            : null;
        if (calendarScopes == null)
        {
            var conflicts = series != null ? await series.CheckAsync(mainWindow) : await _conflictService.CheckConflictsAsync(
                input.RoomId, input.Date, input.StartTime, input.EndTime, null, input.TeacherId, input.StandardId, input.DivisionId,
                input.AcademicMediumId);
            EnsureNoCriticalConflicts(conflicts, "Cannot complete booking");
        }
        else
        {
            foreach (var scope in calendarScopes)
                EnsureNoCriticalConflicts(await _conflictService.CheckScopedConflictsAsync(scope, input.RoomId, input.Date,
                    input.StartTime, input.EndTime, teacherId: input.TeacherId, enforceAcademicCalendar: false), "Cannot complete booking");
        }

        var isAdmin = IsAdministrator();
        var approverId = CurrentUser.Id ?? Guid.Empty;

        Guid? configId = null;

        if (input.IsRecurring && input.RecurringConfig != null)
        {
            var config = new RoomRecurringConfig(
                GuidGenerator.Create(),
                CurrentTenant.Id,
                input.RecurringConfig.RepeatType,
                input.RecurringConfig.UntilDate,
                input.RecurringConfig.RepeatDays != null ? JsonSerializer.Serialize(input.RecurringConfig.RepeatDays) : null,
                null,
                input.RecurringConfig.ExcludeHolidays,
                false,
                input.RecurringConfig.SkipConflictDates
            );
            await _recurringConfigRepository.InsertAsync(config);
            configId = config.Id;

            var children = new List<RoomReservation>();
            foreach (var date in dates)
            {
                var stepConflict = await series!.CheckAsync(mainWindow with { Date = date });

                if (stepConflict.OverallSeverity == "critical" && input.RecurringConfig.SkipConflictDates)
                {
                    continue;
                }

                EnsureNoCriticalConflicts(stepConflict, $"Cannot create recurring booking for {date:yyyy-MM-dd}");

                var subReservation = new RoomReservation(
                    GuidGenerator.Create(), CurrentTenant.Id, input.RoomId, date,
                    input.StartTime, input.EndTime, input.Purpose, input.ReservationType,
                    input.TeacherId, input.StandardId, input.DivisionId, input.SubjectId,
                    input.ReservedFor, input.Remarks, false, configId
                );
                subReservation.SetProperty("CalendarMediumId", input.AcademicMediumId);

                if (isAdmin)
                {
                    subReservation.Approve(approverId, notify: false);
                }

                await EnsureCanAccessReservationAsync(subReservation, "room-reservation-create");
                children.Add(subReservation);
            }
            if (children.Count > 0) await _reservationRepository.InsertManyAsync(children);
        }

        var mainReservation = new RoomReservation(
            GuidGenerator.Create(), CurrentTenant.Id, input.RoomId, input.Date,
            input.StartTime, input.EndTime, input.Purpose, input.ReservationType,
            input.TeacherId, input.StandardId, input.DivisionId, input.SubjectId,
            input.ReservedFor, input.Remarks, input.IsRecurring, configId
        );
        mainReservation.SetProperty("CalendarMediumId", input.AcademicMediumId);

        if (isAdmin)
        {
            mainReservation.Approve(approverId);
        }
        else
        {
            mainReservation.RequestApprovalNotice();
        }

        await EnsureCanAccessReservationAsync(mainReservation, "room-reservation-create");
        await _reservationRepository.InsertAsync(mainReservation);

        var creationAuditLog = new RoomAuditLog(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            input.RoomId,
            mainReservation.Id,
            "Room Reserved",
            CurrentUser.Id ?? Guid.Empty,
            CurrentUser.UserName ?? "System",
            null,
            null,
            $"Room reserved for '{input.Purpose}'."
        );
        await _auditLogRepository.InsertAsync(creationAuditLog);

        return ObjectMapper.Map<RoomReservation, RoomReservationDto>(mainReservation);
    }

    private List<DateTime> GenerateRecurringDates(DateTime start, RecurringConfigDto config)
    {
        var dates = new List<DateTime>();
        var current = start;

        if (config.RepeatType == "daily")
        {
            while (current.AddDays(1) <= config.UntilDate)
            {
                current = current.AddDays(1);
                dates.Add(current);
            }
        }
        else if (config.RepeatType == "weekly" && config.RepeatDays != null)
        {
            while (current.AddDays(1) <= config.UntilDate)
            {
                current = current.AddDays(1);
                var abpDayOfWeekIndex = (int) current.DayOfWeek;
                if (config.RepeatDays.Contains(abpDayOfWeekIndex))
                {
                    dates.Add(current);
                }
            }
        }

        return dates;
    }

    public async Task<List<RoomReservationDto>> GetReservationsAsync(GetReservationsInputDto input)
    {
        var reservations = await _reservationRepository.GetListAsync(r =>
            !r.RecurringConfigId.HasValue || r.IsRecurring);
		var scope = await _userScopeAccessService.GetCurrentUserScopeAsync();
		var canAccessInstituteWideReservations = IsPrivilegedRoomOperator() || scope.IsAdmin || scope.HasAnyAccess;
		reservations = reservations
			.Where(reservation => IsInstituteWideReservation(reservation)
				? canAccessInstituteWideReservations
				: UserScopeQueryExtensions.HasAccessToEntity(reservation, scope))
			.ToList();

        if (input.CreatedDate.HasValue)
        {
            var date = input.CreatedDate.Value.Date;
            reservations = reservations.Where(r => r.CreationTime.Date == date).ToList();
        }

        var currentUserId = CurrentUser.GetId();
        var isAdmin = IsAdministrator();
        var isPrivilegedRoomOperator = IsPrivilegedRoomOperator();
        var visibleUserIds = await GetVisibleReservationUserIdsAsync(currentUserId);

        if (!isAdmin && !await HasClassTeacherAccessAsync())
        {
            reservations = reservations
                .Where(r => r.CreatorId.HasValue && visibleUserIds.Contains(r.CreatorId.Value))
                .ToList();
        }

        var dtos = ObjectMapper.Map<List<RoomReservation>, List<RoomReservationDto>>(reservations);

        // Enrich with room names and building names
        var roomIds = dtos.Select(d => d.RoomId).Distinct().ToList();
        if (roomIds.Count > 0)
        {
            var rooms = await _roomRepository.GetListAsync(r => roomIds.Contains(r.Id));
            var buildings = await _buildingRepository.GetListAsync();
            var buildingLookup = buildings.ToDictionary(b => b.Id, b => b.BuildingName);
            var roomLookup = rooms.ToDictionary(r => r.Id, r => (r.RoomName, r.BuildingId));
            foreach (var dto in dtos)
            {
                if (roomLookup.TryGetValue(dto.RoomId, out var roomInfo))
                {
                    dto.RoomName = roomInfo.RoomName;
                    dto.BuildingName = buildingLookup.TryGetValue(roomInfo.BuildingId, out var bName)
                        ? bName
                        : string.Empty;
                }
            }
        }

        // Enrich with requester name from creation audit logs
        var reservationIds = dtos.Select(d => d.Id).ToList();
        if (reservationIds.Count > 0)
        {
            var createLogs = await _auditLogRepository.GetListAsync(l =>
                l.ReservationId.HasValue &&
                reservationIds.Contains(l.ReservationId.Value) &&
                l.Action == "Room Reserved");
            var creatorByReservationId = createLogs
                .GroupBy(l => l.ReservationId!.Value)
                .ToDictionary(g => g.Key, g => g.First().UserName);
            foreach (var dto in dtos)
            {
                if (creatorByReservationId.TryGetValue(dto.Id, out var creatorName))
                {
                    dto.RequestedBy = creatorName;
                }
            }
        }

        foreach (var dto in dtos)
        {
            dto.CanReview = dto.Status == RoomReservationStatus.PendingApproval &&
                dto.CreatorId.HasValue &&
                CanReviewReservation(
                    dto.CreatorId.Value,
                    currentUserId,
                    isPrivilegedRoomOperator,
                    visibleUserIds);
        }

        var configIds = dtos.Where(d => d.RecurringConfigId.HasValue).Select(d => d.RecurringConfigId!.Value).Distinct().ToList();
        if (configIds.Any())
        {
            var configs = await _recurringConfigRepository.GetListAsync(c => configIds.Contains(c.Id));
            var configDict = configs.ToDictionary(c => c.Id, c => c.UntilDate);
            foreach (var dto in dtos)
            {
                if (dto.RecurringConfigId.HasValue && configDict.TryGetValue(dto.RecurringConfigId.Value, out var untilDate))
                {
                    dto.RecurringUntilDate = untilDate;
                }
            }
        }

        return dtos;
    }

    [UnitOfWork(true)]
    [Authorize(ManagePermission)]
    public async Task<RoomReservationDto> UpdateReservationAsync(Guid id, CreateRoomReservationDto input)
    {
        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>().AcquireAsync(CurrentTenant.Id,
            new[] { input.RoomId, input.TeacherId.GetValueOrDefault() });
        var reservation = await _reservationRepository.GetAsync(id);
		await EnsureCanAccessReservationAsync(reservation, "room-reservation-update");
		await EnsureAssessmentOwnerAsync(id);

        var conflicts = await _conflictService.CheckConflictsAsync(
            input.RoomId, input.Date, input.StartTime, input.EndTime, id,
            input.TeacherId, input.StandardId, input.DivisionId, input.AcademicMediumId ?? ReservationCalendarMedium(reservation)
        );

        if (conflicts.OverallSeverity == "critical")
        {
            throw new Volo.Abp.UserFriendlyException("Cannot update booking: Critical conflicts detected.");
        }

        var oldValJson = JsonSerializer.Serialize(reservation);

        if (input.AcademicMediumId.HasValue) reservation.SetProperty("CalendarMediumId", input.AcademicMediumId);
        reservation.Update(
            input.RoomId,
            input.Date,
            input.StartTime,
            input.EndTime,
            input.Purpose,
            input.ReservationType,
            input.TeacherId,
            input.StandardId,
            input.DivisionId,
            input.SubjectId,
            input.ReservedFor,
            input.Remarks
        );
		await EnsureCanAccessReservationAsync(reservation, "room-reservation-update");

        await _reservationRepository.UpdateAsync(reservation);

        var newValJson = JsonSerializer.Serialize(reservation);

        // Log audit log
        var auditLog = new RoomAuditLog(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            input.RoomId,
            id,
            "Updated",
            CurrentUser.Id ?? Guid.Empty,
            CurrentUser.UserName ?? "System",
            oldValJson,
            newValJson,
            "Reservation updated via App Service."
        );
        await _auditLogRepository.InsertAsync(auditLog);

        return ObjectMapper.Map<RoomReservation, RoomReservationDto>(reservation);
    }

    [UnitOfWork(true)]
    [Authorize(ManagePermission)]
    public async Task CancelReservationAsync(Guid id, string reason)
    {
        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>().AcquireAsync(CurrentTenant.Id, new[] { id });
        await EnsureAssessmentOwnerAsync(id);
        await CancelReservationCoreAsync(id, reason);
    }

    internal async Task CancelAssessmentReservationAsync(Guid id, Guid assessmentSessionId, string reason)
    {
        var session = await LazyServiceProvider.LazyGetRequiredService<AdmissionAssessmentSessionService>().GetAsync(assessmentSessionId);
        if (session.RoomReservationId != id) throw new Volo.Abp.BusinessException(AdmissionAssessmentErrorCodes.InvalidState, "The reservation does not belong to this assessment session.");
        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>().AcquireAsync(CurrentTenant.Id, new[] { id, assessmentSessionId });
        await CancelReservationCoreAsync(id, reason);
    }

    internal async Task RenameAssessmentReservationAsync(Guid id, Guid assessmentSessionId, string name)
    {
        var session = await LazyServiceProvider.LazyGetRequiredService<AdmissionAssessmentSessionService>().GetAsync(assessmentSessionId);
        if (session.RoomReservationId != id) throw new Volo.Abp.BusinessException(AdmissionAssessmentErrorCodes.InvalidState, "The reservation does not belong to this assessment session.");
        var reservation = await _reservationRepository.GetAsync(id);
        await EnsureCanAccessReservationAsync(reservation, "assessment-room-metadata-update");
        var previous = JsonSerializer.Serialize(reservation);
        reservation.Update(reservation.RoomId, reservation.Date, reservation.StartTime, reservation.EndTime, name,
            reservation.ReservationType, reservation.TeacherId, reservation.StandardId, reservation.DivisionId, reservation.SubjectId, reservation.ReservedFor, reservation.Remarks);
        await _reservationRepository.UpdateAsync(reservation);
        await _auditLogRepository.InsertAsync(new RoomAuditLog(GuidGenerator.Create(), CurrentTenant.Id, reservation.RoomId,
            id, "Assessment metadata updated", CurrentUser.Id ?? Guid.Empty, CurrentUser.UserName ?? "System",
            previous, JsonSerializer.Serialize(reservation), "Assessment name changed; room approval remains valid."));
    }

    private async Task EnsureAssessmentOwnerAsync(Guid reservationId)
    {
        if (await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionAssessmentSession, Guid>>()
            .AnyAsync(session => session.RoomReservationId == reservationId && !session.IsCancelled))
            throw new Volo.Abp.BusinessException(AdmissionAssessmentErrorCodes.InvalidState, "Manage this room reservation from Admissions Assessments so applicant bookings stay consistent.");
    }

    private async Task CancelReservationCoreAsync(Guid id, string reason)
    {
        var reservation = await _reservationRepository.GetAsync(id);
		await EnsureCanAccessReservationAsync(reservation, "room-reservation-cancel");
        var oldValJson = JsonSerializer.Serialize(reservation);

        reservation.Cancel(CurrentUser.Id ?? Guid.Empty, reason);
        await _reservationRepository.UpdateAsync(reservation);

        if (reservation.IsRecurring && reservation.RecurringConfigId.HasValue)
        {
            var children = await _reservationRepository.GetListAsync(r =>
                r.RecurringConfigId == reservation.RecurringConfigId.Value &&
                !r.IsRecurring);
            foreach (var child in children)
            {
                child.Cancel(CurrentUser.Id ?? Guid.Empty, reason, notify: false);
                await _reservationRepository.UpdateAsync(child);
            }
        }

        var newValJson = JsonSerializer.Serialize(reservation);

        var auditLog = new RoomAuditLog(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            reservation.RoomId,
            id,
            "Cancelled",
            CurrentUser.Id ?? Guid.Empty,
            CurrentUser.UserName ?? "System",
            oldValJson,
            newValJson,
            $"Reservation cancelled: {reason}"
        );
        await _auditLogRepository.InsertAsync(auditLog);
    }
}
